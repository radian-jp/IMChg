using IMChg.Config;
using IMChg.Imaging;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.IO.Hashing;

namespace IMChg.Conversion;

internal sealed class ConversionResult
{
    public required ConversionPlan Plan { get; init; }
    public DateTime Started { get; init; }
    public TimeSpan Elapsed { get; set; }
    public bool Canceled { get; set; }
    public int Threads { get; init; }

    /// <summary>変換できたものの、元のサイズと変換後のサイズの合計。圧縮ファイルは、そのファイルのサイズ</summary>
    public (long Before, long After) GetSizes()
    {
        long before = 0, after = 0;
        foreach (var unit in Plan.Units)
        {
            if (unit.IsArchive)
            {
                if (unit.Status != ItemStatus.Converted)
                    continue;
                before += unit.ArchiveSize;
                after += unit.ArchiveOutputSize;
            }
            else
            {
                foreach (var item in unit.Items.Where(x => x.Status == ItemStatus.Converted))
                {
                    before += item.Size;
                    after += item.OutputSize;
                }
            }
        }
        return (before, after);
    }

    public int Count(ItemStatus status) => Plan.Units.Sum(x => x.Items.Count(y => y.Status == status));
}

/// <summary>
/// 進行状況。変換中に、画面から読み取る
/// </summary>
internal sealed class ConversionProgress(int threads, int totalCount, long totalBytes)
{
    public int TotalCount { get; } = totalCount;
    public long TotalBytes { get; } = totalBytes;
    public int DoneCount, FailedCount, SkippedCount, ConvertedCount;
    public long DoneBytes, ConvertedBytesIn, ConvertedBytesOut;

    /// <summary>それぞれのスレッドが変換しているもの。待っている間は null</summary>
    public PlanItem?[] Current { get; } = new PlanItem?[threads];
}

/// <summary>
/// 計画に従って変換する。元のファイルには手を加えない
/// </summary>
internal sealed class ConversionEngine
{
    private const string TempExtension = ".imchg-tmp";

    /// <summary>1 つの圧縮ファイルで、変換を待つために読み込んでおく量の上限</summary>
    private const long MaxArchiveBuffer = 256L << 20;

    /// <summary>7z と RAR で、変換しないファイルをメモリに読み込むサイズの上限</summary>
    private const long MaxKeptBuffer = 16L << 20;

    /// <summary>同時に読み込んでおく PDF の合計の上限。これより大きい PDF は、1 つだけで読み込む</summary>
    private const long MaxDocumentBuffer = 512L << 20;

    private readonly ConversionPlan _plan;
    private readonly AppConfig _config;
    private readonly int _threads;
    private readonly ImageConverter _converter;

    /// <summary>同時に読み込んでおく PDF の量を制限する</summary>
    private readonly MemoryGate _documentGate = new(MaxDocumentBuffer);
    private readonly BlockingCollection<Action<int>> _queue;
    private CancellationToken _token;

    public ConversionProgress Progress { get; }

    public ConversionEngine(ConversionPlan plan, AppConfig config)
    {
        _plan = plan;
        _config = config;
        _threads = config.ActualThreads;
        RsImage.LimitThreads(_threads);
        _converter = new(new(config.SkipTransparent, config.SkipMultiFrame, config.SkipIfNotSmaller), MemoryGate.CreateDefault());
        _queue = new(_threads * 2);
        Progress = new(_threads, plan.ItemCount, plan.Units.Sum(x => x.Items.Sum(y => y.Size)));
    }

    /// <summary>
    /// 変換が終わるまで待つ。中断した場合は、変換中のものだけを終わらせてから戻る。
    /// </summary>
    public ConversionResult Run(CancellationToken token)
    {
        _token = token;
        var result = new ConversionResult { Plan = _plan, Started = DateTime.Now, Threads = _threads };
        var watch = Stopwatch.StartNew();

        // 画面の操作を妨げないよう、優先度を少し下げる
        var workers = StartThreads(_threads, ThreadPriority.BelowNormal, index =>
        {
            foreach (var action in _queue.GetConsumingEnumerable())
                action(index);
        });

        // 画像の数が少ない圧縮ファイルが多くても、スレッドが余らないようにする
        var archives = new ConcurrentQueue<WorkUnit>(_plan.Units.Where(x => x.IsArchive));
        var readers = StartThreads(Math.Min(archives.Count, Math.Clamp(_threads / 2, 2, 8)), ThreadPriority.Normal, _ =>
        {
            while (!_token.IsCancellationRequested && archives.TryDequeue(out var unit))
                ConvertArchive(unit);
        });

        foreach (var unit in _plan.Units.Where(x => !x.IsArchive))
        {
            foreach (var item in unit.Items)
            {
                if (_token.IsCancellationRequested)
                    break;
                _queue.Add(worker => ConvertFile(item, worker));
            }
        }

        foreach (var thread in readers)
            thread.Join();
        _queue.CompleteAdding();
        foreach (var thread in workers)
            thread.Join();

        result.Elapsed = watch.Elapsed;
        result.Canceled = _token.IsCancellationRequested && result.Count(ItemStatus.Pending) > 0;
        return result;
    }

    private static List<Thread> StartThreads(int count, ThreadPriority priority, Action<int> action)
    {
        var threads = new List<Thread>();
        for (var i = 0; i < count; i++)
        {
            var index = i;
            var thread = new Thread(() => action(index)) { IsBackground = true, Priority = priority, Name = $"変換 {index}" };
            thread.Start();
            threads.Add(thread);
        }
        return threads;
    }

    #region フォルダのファイル

    private void ConvertFile(PlanItem item, int worker)
    {
        if (_token.IsCancellationRequested)
            return;

        Begin(item, worker);
        try
        {
            if (item.IsRenameOnly)
            {
                Rename(item);
                End(item, worker, item.Status, item.OutputSize);
                return;
            }
            var source = new FileInfo(item.SourcePath);
            var (created, modified) = (source.CreationTimeUtc, source.LastWriteTimeUtc);
            ConvertOutcome outcome;
            using (var input = NativeBuffer.ReadFile(item.SourcePath))
                outcome = _converter.Convert(input, item.Rule, input.Length, _token);
            using (outcome)
            {
                if (outcome.Data is { } data)
                {
                    WriteFile(item.OutputPath, data, _config.KeepTimestamp ? (created, modified) : null);
                    item.OutputSize = data.Length;
                    item.SourceTime = modified;
                }
                (item.Status, item.Message) = (outcome.Status, outcome.Message);
                if (CanRenameInstead(item, outcome.Status))
                    Rename(item);
            }
        }
        catch (OperationCanceledException)
        {
            // 未処理のままにする
        }
        catch (Exception ex)
        {
            (item.Status, item.Message) = (ItemStatus.Failed, ex.Message);
        }
        End(item, worker, item.Status, item.OutputSize);
    }

    /// <summary>変換しなかった場合に、代わりに拡張子だけを揃えるか。JPEG → JPEG などの同じ形式で、拡張子が変わる場合だけ</summary>
    private bool CanRenameInstead(PlanItem item, ItemStatus status)
        => _config.NormalizeExtensions && status is (ItemStatus.NotSmaller or ItemStatus.Skipped)
            && item.Rule.Input == item.Rule.Output && !item.ReplacesSource;

    /// <summary>中身は変わらず、名前も戻せるため、コピーは作らない。すでにあるファイルは上書きしない</summary>
    private static void Rename(PlanItem item)
    {
        File.Move(item.SourcePath, item.OutputPath);
        (item.Status, item.Message, item.OutputSize) = (ItemStatus.Renamed, "", item.Size);
    }

    /// <summary>途中で終了しても不完全なファイルが残らないよう、別の名前で書いてから名前を変える。すでにあるファイルは上書きしない</summary>
    private static void WriteFile(string path, NativeBuffer data, (DateTime Created, DateTime Modified)? times)
    {
        var tempPath = path + TempExtension;
        try
        {
            using (var handle = File.OpenHandle(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, preallocationSize: data.Length))
            {
                RandomAccess.Write(handle, data.Span, 0);
                if (times is { } value)
                {
                    File.SetCreationTimeUtc(handle, value.Created);
                    File.SetLastWriteTimeUtc(handle, value.Modified);
                }
            }
            File.Move(tempPath, path);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    #endregion

    private void Begin(PlanItem item, int worker)
    {
        if (item.Unit.State == UnitState.Waiting)
            item.Unit.State = UnitState.Running;
        Progress.Current[worker] = item;
    }

    private void End(PlanItem item, int worker, ItemStatus status, long outputSize)
    {
        Progress.Current[worker] = null;
        Count(item, status, outputSize);
    }

    /// <summary>進行状況に、終わったものとして加える</summary>
    private void Count(PlanItem item, ItemStatus status, long outputSize)
    {
        if (status == ItemStatus.Pending)
            return;

        switch (status)
        {
            case ItemStatus.Converted:
                Interlocked.Increment(ref Progress.ConvertedCount);
                Interlocked.Add(ref Progress.ConvertedBytesIn, item.Size);
                Interlocked.Add(ref Progress.ConvertedBytesOut, outputSize);
                break;
            case ItemStatus.Failed:
                Interlocked.Increment(ref Progress.FailedCount);
                break;
            default:
                Interlocked.Increment(ref Progress.SkippedCount);
                break;
        }
        Interlocked.Add(ref Progress.DoneBytes, item.Size);
        Interlocked.Increment(ref Progress.DoneCount);

        // 圧縮ファイルは、書き込みが終わるまで完了にしない
        if (Interlocked.Increment(ref item.Unit.DoneCount) == item.Unit.Items.Count && !item.Unit.IsArchive)
            item.Unit.State = UnitState.Done;
    }

    #region 圧縮ファイル

    /// <param name="Data">書き込むまで残しておく、変換前のデータ。読み直せる場合は null</param>
    private readonly record struct PendingEntry(ArchiveItem Entry, PlanItem? Item, Task<ConvertOutcome>? Task, NativeBuffer? Data)
    {
        public long Size => Item != null || Data != null ? Entry.Length : 0;
    }

    private void ConvertArchive(WorkUnit unit)
    {
        unit.State = UnitState.Running;
        var tempPath = unit.ArchiveOutputPath + TempExtension;
        var outcomes = new List<(PlanItem Item, ItemStatus Status, string Message, long Size)>();
        try
        {
            if (unit.IsDocument ? ConvertDocument(unit, tempPath, outcomes) : Rebuild(unit, tempPath, outcomes))
            {
                VerifyZip(unit, tempPath);
                var size = new FileInfo(tempPath).Length;
                if (_config.SkipArchiveIfNotSmaller && size >= unit.ArchiveSize)
                {
                    File.Delete(tempPath);
                    unit.Status = ItemStatus.NotSmaller;
                    unit.Message = $"作り直した ZIP が {size:#,0} バイトで、小さくなりません";
                }
                else
                {
                    if (_config.KeepTimestamp)
                    {
                        File.SetCreationTimeUtc(tempPath, File.GetCreationTimeUtc(unit.Path));
                        File.SetLastWriteTimeUtc(tempPath, unit.SourceTime);
                    }
                    File.Move(tempPath, unit.ArchiveOutputPath);
                    unit.ArchiveOutputSize = size;
                    unit.Status = ItemStatus.Converted;
                }
            }
            else
            {
                TryDelete(tempPath);
                unit.Status = ItemStatus.Skipped;
                unit.Message = "変換できた画像がありません";
            }
        }
        catch (OperationCanceledException)
        {
            TryDelete(tempPath);
            return; // 中の画像は、すべて未処理のままにする
        }
        catch (Exception ex)
        {
            TryDelete(tempPath);
            unit.Status = ItemStatus.Failed;
            unit.Message = ArchiveSource.Describe(ex, unit.Path);
        }

        foreach (var (item, status, message, size) in outcomes)
        {
            // ZIP を作れなかった場合は、変換できていても結果は残らない
            var lost = status is (ItemStatus.Converted or ItemStatus.Renamed) && unit.Status != ItemStatus.Converted;
            item.Status = lost ? unit.Status : status;
            item.Message = lost ? "ZIP を作らなかったため、変換していません" : message;
            item.OutputSize = lost ? 0 : size;
        }
        foreach (var item in unit.Items.Where(x => x.Status == ItemStatus.Pending && unit.Status == ItemStatus.Failed))
            (item.Status, item.Message) = (ItemStatus.Failed, unit.IsDocument ? "PDF を処理できませんでした" : "圧縮ファイルを処理できませんでした");
        unit.State = UnitState.Done;
    }

    /// <returns>1 件も変換できず、新しい ZIP を作らなかった場合は false</returns>
    private bool Rebuild(WorkUnit unit, string tempPath, List<(PlanItem, ItemStatus, string, long)> outcomes)
    {
        var info = new FileInfo(unit.Path);
        using var source = ArchiveSource.Open(unit.Path);
        CheckUnchanged(unit, info, source.Items.Count);

        var targets = unit.Items.ToDictionary(x => x.EntryIndex);
        var replaced = FindReplaced(unit, source);
        var pending = new Queue<PendingEntry>();
        var kept = new List<ArchiveItem>();
        long buffered = 0;
        var hasConverted = false;
        ZipArchive? output = null;
        try
        {
            foreach (var sourceEntry in source.Read())
            {
                var entry = sourceEntry;
                _token.ThrowIfCancellationRequested();
                // 置き換えるものを変換できなかった場合は、最後に加える
                if (replaced.ContainsKey(entry.Index))
                    continue;
                targets.TryGetValue(entry.Index, out var item);
                if (item is { IsRenameOnly: true })
                {
                    // 新しい名前で、変換しない項目と同じようにコピーする
                    outcomes.Add((item, ItemStatus.Renamed, "", item.Size));
                    Count(item, ItemStatus.Renamed, item.Size);
                    entry = WithOutputName(entry, item);
                    item = null;
                }
                if (item != null)
                {
                    var input = ReadEntry(source, entry);
                    pending.Enqueue(new(entry, item, EnqueueEntry(entry, item, input, source.IsSequential), source.IsSequential ? input : null));
                }
                else if (!source.IsSequential || entry.Length == 0)
                {
                    pending.Enqueue(new(entry, null, null, null));
                }
                else if (entry.Length <= MaxKeptBuffer)
                {
                    pending.Enqueue(new(entry, null, null, ReadEntry(source, entry)));
                }
                else
                {
                    // 大きいファイルはメモリに置かず、前のものをすべて書き終えてから、直接コピーする
                    while (pending.Count > 0)
                        WriteNext();
                    CopyEntry(source, entry, output ??= CreateOutput());
                    continue;
                }
                buffered += pending.Last().Size;

                while (pending.TryPeek(out var head) &&
                    (head.Task is null or { IsCompleted: true } || pending.Count > _threads * 2 || buffered > MaxArchiveBuffer))
                {
                    WriteNext();
                }
            }
            while (pending.Count > 0)
                WriteNext();

            if (!hasConverted)
                return false;
            CopyNotReplaced(unit, replaced, outcomes, output!);
            output!.Comment = source.Comment;
            output.Dispose();
            output = null;
            return true;
        }
        finally
        {
            // 中断やエラーの場合も、変換中のものが終わるのを待って、メモリを解放する
            foreach (var entry in pending)
            {
                if (entry.Task is { } task)
                    ((Task)task).ContinueWith(_ => { if (task.IsCompletedSuccessfully) task.Result.Dispose(); }, TaskScheduler.Default).Wait();
                entry.Data?.Dispose();
            }
            output?.Dispose();
        }

        void WriteNext()
        {
            _token.ThrowIfCancellationRequested();
            var next = pending.Peek();
            next.Task?.Wait(CancellationToken.None);
            pending.Dequeue();
            buffered -= next.Size;
            using var original = next.Data;
            using var outcome = next.Task?.Result;
            if (outcome != null)
            {
                if (outcome.Status == ItemStatus.Pending)
                    throw new OperationCanceledException();
                if (CanRenameInstead(next.Item!, outcome.Status))
                {
                    outcomes.Add((next.Item!, ItemStatus.Renamed, "", next.Entry.Length));
                    next = next with { Entry = WithOutputName(next.Entry, next.Item!) };
                }
                else
                {
                    outcomes.Add((next.Item!, outcome.Status, outcome.Message, outcome.Data?.Length ?? 0));
                }
            }

            if (outcome?.Data is { } data)
            {
                hasConverted = true;
                output ??= CreateOutput();
                var name = WithOutputName(next.Entry, next.Item!).FullName;
                using var stream = CreateEntry(output, next.Entry, name, next.Item!.Rule.Output).Open();
                stream.Write(data.Span);
            }
            else if (original != null)
            {
                output ??= CreateOutput();
                using var stream = CreateEntry(output, next.Entry).Open();
                stream.Write(original.Span);
            }
            else if (output == null)
            {
                // 読み直せる場合は、変換できたものがあると分かってから、新しい ZIP を作り始める
                kept.Add(next.Entry);
            }
            else
            {
                CopyEntry(source, next.Entry, output);
            }
        }

        ZipArchive CreateOutput()
        {
            var archive = new ZipArchive(new FileStream(tempPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 18), ZipArchiveMode.Create);
            foreach (var entry in kept)
                CopyEntry(source, entry, archive);
            kept.Clear();
            return archive;
        }
    }

    /// <returns>変換したもので置き換える項目の番号と、置き換えるもの</returns>
    private static Dictionary<int, PlanItem> FindReplaced(WorkUnit unit, ArchiveSource source)
    {
        var replaced = new Dictionary<int, PlanItem>();
        var updates = unit.Items.Where(x => x.UpdatesExisting).ToDictionary(
            x => Normalize(ArchiveSource.Split(source.Items[x.EntryIndex].FullName).Folder + x.DefaultOutputName), StringComparer.OrdinalIgnoreCase);
        if (updates.Count == 0)
            return replaced;
        foreach (var entry in source.Items)
        {
            if (!entry.IsDirectory && updates.TryGetValue(Normalize(entry.FullName), out var item) && entry.Index != item.EntryIndex)
                replaced[entry.Index] = item;
        }
        return replaced;

        static string Normalize(string name) => name.Replace('/', '\\');
    }

    /// <summary>置き換えるものを変換できなかった項目を、そのまま残す</summary>
    private void CopyNotReplaced(WorkUnit unit, Dictionary<int, PlanItem> replaced, List<(PlanItem Item, ItemStatus Status, string, long)> outcomes, ZipArchive output)
    {
        var done = outcomes.Where(x => x.Status is ItemStatus.Converted or ItemStatus.Renamed).Select(x => x.Item).ToHashSet();
        var rest = replaced.Where(x => !done.Contains(x.Value)).Select(x => x.Key).ToHashSet();
        unit.ReplacedCount = replaced.Count - rest.Count;
        if (rest.Count == 0)
            return;

        // 7z と RAR は、前から順に 1 回だけ読めるため、開き直す
        using var source = ArchiveSource.Open(unit.Path);
        foreach (var entry in source.Read())
        {
            _token.ThrowIfCancellationRequested();
            if (rest.Remove(entry.Index))
                CopyEntry(source, entry, output);
            if (rest.Count == 0)
                return;
        }
    }

    private static void CheckUnchanged(WorkUnit unit, FileInfo info, int count)
    {
        if (count != unit.EntryCount || info.Length != unit.ArchiveSize || info.LastWriteTimeUtc != unit.SourceTime)
            throw new IOException("変換を始めた後に、ファイルが変更されました");
    }

    /// <summary>
    /// PDF のページを画像にして、ZIP に入れる。ページが欠けた ZIP を残して、元の PDF を削除することがないよう、
    /// 1 ページでも変換できなければ、例外を発生させる
    /// </summary>
    private bool ConvertDocument(WorkUnit unit, string tempPath, List<(PlanItem, ItemStatus, string, long)> outcomes)
    {
        _documentGate.Enter(unit.ArchiveSize, _token);
        try
        {
            var info = new FileInfo(unit.Path);
            using var document = PdfDocument.Open(unit.Path);
            CheckUnchanged(unit, info, document.PageCount);
            var modified = info.LastWriteTime;
            // ZIP に記録できる範囲にする
            modified = modified.Year < 1980 ? new DateTime(1980, 1, 1) : modified.Year > 2107 ? new DateTime(2107, 12, 31) : modified;

            var pending = new Queue<(PlanItem Item, Task<ConvertOutcome> Task)>();
            try
            {
                using var output = new ZipArchive(new FileStream(tempPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 18), ZipArchiveMode.Create);
                foreach (var item in unit.Items)
                {
                    _token.ThrowIfCancellationRequested();
                    pending.Enqueue((item, Enqueue(item, () => _converter.ConvertPage(document, item.EntryIndex, _config.PdfDpi, item.Rule, _token))));
                    while (pending.TryPeek(out var head) && (head.Task.IsCompleted || pending.Count > _threads * 2))
                        WriteNext(output);
                }
                while (pending.Count > 0)
                    WriteNext(output);
                return true;
            }
            finally
            {
                // 中断やエラーの場合も、描画中のページが終わるのを待ってから、PDF を閉じる
                foreach (var (_, task) in pending)
                    task.Result.Dispose();
            }

            void WriteNext(ZipArchive output)
            {
                _token.ThrowIfCancellationRequested();
                var (item, task) = pending.Peek();
                task.Wait(CancellationToken.None);
                pending.Dequeue();
                using var outcome = task.Result;
                if (outcome.Status == ItemStatus.Pending)
                    throw new OperationCanceledException();
                outcomes.Add((item, outcome.Status, outcome.Message, outcome.Data?.Length ?? 0));
                if (outcome.Data is not { } data)
                    throw new IOException($"{item.DisplayName}目を変換できないため、ZIP を作りませんでした（{outcome.Message}）");
                var entry = new ArchiveItem(item.EntryIndex, item.OutputName, data.Length) { LastWriteTime = modified };
                using var stream = CreateEntry(output, entry, item.OutputName, item.Rule.Output).Open();
                stream.Write(data.Span);
            }
        }
        finally
        {
            _documentGate.Exit(unit.ArchiveSize);
        }
    }

    private static ArchiveItem WithOutputName(ArchiveItem entry, PlanItem item)
        => entry with { FullName = ArchiveSource.Split(entry.FullName).Folder + item.OutputName };

    /// <param name="keepsInput">変換した後も、変換前のデータを残す</param>
    private Task<ConvertOutcome> EnqueueEntry(ArchiveItem entry, PlanItem item, NativeBuffer input, bool keepsInput)
    {
        // 無圧縮にする場合は、残しても展開したサイズになるため、それと比べる
        var compareSize = _config.StoreZip ? entry.Length : entry.CompressedLength;
        return Enqueue(item, () =>
        {
            try
            {
                return _converter.Convert(input, item.Rule, compareSize, _token);
            }
            finally
            {
                if (!keepsInput)
                    input.Dispose();
            }
        }, keepsInput ? null : input);
    }

    /// <summary>変換を、スレッドが空くのを待つ列に加える</summary>
    /// <param name="canceled">中断して変換しなかった場合に、解放するもの</param>
    private Task<ConvertOutcome> Enqueue(PlanItem item, Func<ConvertOutcome> convert, IDisposable? canceled = null)
    {
        var completion = new TaskCompletionSource<ConvertOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Add(worker =>
        {
            ConvertOutcome outcome;
            Begin(item, worker);
            try
            {
                if (_token.IsCancellationRequested)
                {
                    canceled?.Dispose();
                    outcome = new(ItemStatus.Pending);
                }
                else
                {
                    outcome = convert();
                }
            }
            catch (OperationCanceledException)
            {
                outcome = new(ItemStatus.Pending);
            }
            catch (Exception ex)
            {
                outcome = new(ItemStatus.Failed, ex.Message);
            }
            End(item, worker, outcome.Status, outcome.Data?.Length ?? 0);
            completion.SetResult(outcome);
        });
        return completion.Task;
    }

    /// <summary>項目の中身を読み、壊れていないことを確かめる</summary>
    internal static NativeBuffer ReadEntry(ArchiveSource source, ArchiveItem entry)
    {
        var buffer = new NativeBuffer(entry.Length);
        try
        {
            using var stream = source.OpenItem(entry);
            stream.ReadExactly(buffer.Span);
            if (stream.ReadByte() >= 0 || (entry.Crc32 is { } crc && Crc32.HashToUInt32(buffer.Span) != crc))
                throw new InvalidDataException($"{entry.FullName} が壊れています");
            return buffer;
        }
        catch (EndOfStreamException)
        {
            buffer.Dispose();
            throw new InvalidDataException($"{entry.FullName} が壊れています");
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    /// <summary>変換せずに残す項目</summary>
    private ZipArchiveEntry CreateEntry(ZipArchive output, ArchiveItem source)
        => CreateEntry(output, source, source.FullName, ImageFormats.FromExtension(Path.GetExtension(source.FullName)));

    private ZipArchiveEntry CreateEntry(ZipArchive output, ArchiveItem source, string name, ImageFormat? format)
    {
        // 圧縮済みの画像は、さらに圧縮してもほとんど小さくならない
        var compressed = format is ImageFormat.Jpeg or ImageFormat.Png or ImageFormat.WebP or ImageFormat.Avif or ImageFormat.Gif;
        var entry = output.CreateEntry(name, _config.StoreZip || compressed ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
        entry.LastWriteTime = source.LastWriteTime;
        entry.ExternalAttributes = source.ExternalAttributes;
        entry.Comment = source.Comment;
        return entry;
    }

    private void CopyEntry(ArchiveSource archive, ArchiveItem source, ZipArchive output)
    {
        var entry = CreateEntry(output, source);
        if (source.IsDirectory)
            return;
        using var from = archive.OpenItem(source);
        using var to = entry.Open();
        var crc = new Crc32();
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 17);
        try
        {
            long length = 0;
            for (int read; (read = from.Read(buffer)) > 0; length += read)
            {
                _token.ThrowIfCancellationRequested();
                crc.Append(buffer.AsSpan(0, read));
                to.Write(buffer, 0, read);
            }
            if (length != source.Length || (source.Crc32 is { } expected && crc.GetCurrentHashAsUInt32() != expected))
                throw new InvalidDataException($"{source.FullName} が壊れています");
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>元のファイルを削除してもよいよう、作った ZIP を開けることを確かめる</summary>
    private static void VerifyZip(WorkUnit unit, string path)
    {
        using var archive = ArchiveSource.OpenZip(path);
        if (archive.Items.Count != unit.EntryCount - unit.ReplacedCount)
            throw new IOException("作り直した ZIP の中身が、元のファイルと合いません");
    }

    #endregion

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Common.Logger.Shared.Warn(ex.ToString());
        }
    }
}
