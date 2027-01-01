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

    /// <summary>変換できたものの、元のサイズと変換後のサイズの合計。ZIP は、ZIP ファイルのサイズ</summary>
    public (long Before, long After) GetSizes()
    {
        long before = 0, after = 0;
        foreach (var unit in Plan.Units)
        {
            if (unit.IsZip)
            {
                if (unit.Status != ItemStatus.Converted)
                    continue;
                before += unit.ZipSize;
                after += unit.ZipOutputSize;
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

    /// <summary>1 つの ZIP で、変換を待つために読み込んでおく量の上限</summary>
    private const long MaxZipBuffer = 256L << 20;

    private readonly ConversionPlan _plan;
    private readonly AppConfig _config;
    private readonly int _threads;
    private readonly ImageConverter _converter;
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

        // 画像の数が少ない ZIP が多くても、スレッドが余らないようにする
        var zips = new ConcurrentQueue<WorkUnit>(_plan.Units.Where(x => x.IsZip));
        var readers = StartThreads(Math.Min(zips.Count, Math.Clamp(_threads / 2, 2, 8)), ThreadPriority.Normal, _ =>
        {
            while (!_token.IsCancellationRequested && zips.TryDequeue(out var unit))
                ConvertZip(unit);
        });

        foreach (var unit in _plan.Units.Where(x => !x.IsZip))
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

        // ZIP は、書き込みが終わるまで完了にしない
        if (Interlocked.Increment(ref item.Unit.DoneCount) == item.Unit.Items.Count && !item.Unit.IsZip)
            item.Unit.State = UnitState.Done;
    }

    #region ZIP

    private readonly record struct PendingEntry(ZipArchiveEntry Entry, PlanItem? Item, Task<ConvertOutcome>? Task, long Size);

    private void ConvertZip(WorkUnit unit)
    {
        unit.State = UnitState.Running;
        var tempPath = unit.ZipOutputPath + TempExtension;
        var outcomes = new List<(PlanItem Item, ItemStatus Status, string Message, long Size)>();
        try
        {
            if (RebuildZip(unit, tempPath, outcomes))
            {
                VerifyZip(unit, tempPath);
                var size = new FileInfo(tempPath).Length;
                if (_config.SkipIfNotSmaller && size >= unit.ZipSize)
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
                    File.Move(tempPath, unit.ZipOutputPath);
                    unit.ZipOutputSize = size;
                    unit.Status = ItemStatus.Converted;
                }
            }
            else
            {
                unit.Status = ItemStatus.Skipped;
                unit.Message = "変換できた画像がありません";
            }
        }
        catch (OperationCanceledException)
        {
            TryDelete(tempPath);
            return; // ZIP の中の画像は、すべて未処理のままにする
        }
        catch (Exception ex)
        {
            TryDelete(tempPath);
            unit.Status = ItemStatus.Failed;
            unit.Message = ex is InvalidDataException ? $"ZIP を読み取れません（{ex.Message}）" : ex.Message;
        }

        foreach (var (item, status, message, size) in outcomes)
        {
            // ZIP を作れなかった場合は、変換できていても結果は残らない
            var lost = status == ItemStatus.Converted && unit.Status != ItemStatus.Converted;
            item.Status = lost ? unit.Status : status;
            item.Message = lost ? "ZIP を作り直さなかったため、変換していません" : message;
            item.OutputSize = lost ? 0 : size;
        }
        foreach (var item in unit.Items.Where(x => x.Status == ItemStatus.Pending && unit.Status == ItemStatus.Failed))
            (item.Status, item.Message) = (ItemStatus.Failed, "ZIP を処理できませんでした");
        unit.State = UnitState.Done;
    }

    /// <returns>1 件も変換できず、新しい ZIP を作らなかった場合は false</returns>
    private bool RebuildZip(WorkUnit unit, string tempPath, List<(PlanItem, ItemStatus, string, long)> outcomes)
    {
        var info = new FileInfo(unit.Path);
        using var source = ZipOpener.Open(unit.Path);
        if (source.Entries.Count != unit.EntryCount || info.Length != unit.ZipSize || info.LastWriteTimeUtc != unit.SourceTime)
            throw new IOException("変換を始めた後に、ZIP が変更されました");

        var targets = unit.Items.ToDictionary(x => x.EntryIndex);
        var pending = new Queue<PendingEntry>();
        var kept = new List<ZipArchiveEntry>();
        long buffered = 0;
        ZipArchive? output = null;
        try
        {
            for (var i = 0; i < source.Entries.Count; i++)
            {
                _token.ThrowIfCancellationRequested();
                var entry = source.Entries[i];
                if (targets.TryGetValue(i, out var item))
                {
                    pending.Enqueue(new(entry, item, EnqueueEntry(entry, item), entry.Length));
                    buffered += entry.Length;
                }
                else
                {
                    pending.Enqueue(new(entry, null, null, 0));
                }

                while (pending.TryPeek(out var head) &&
                    (head.Task is null or { IsCompleted: true } || pending.Count > _threads * 2 || buffered > MaxZipBuffer))
                {
                    WriteNext();
                }
            }
            while (pending.Count > 0)
                WriteNext();

            if (output == null)
                return false;
            output.Comment = source.Comment;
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
            }
            output?.Dispose();
        }

        void WriteNext()
        {
            _token.ThrowIfCancellationRequested();
            var next = pending.Peek();
            if (next.Task == null)
            {
                pending.Dequeue();
                Keep(next.Entry);
                return;
            }

            next.Task.Wait(CancellationToken.None);
            pending.Dequeue();
            buffered -= next.Size;
            using var outcome = next.Task.Result;
            if (outcome.Status == ItemStatus.Pending)
                throw new OperationCanceledException();
            outcomes.Add((next.Item!, outcome.Status, outcome.Message, outcome.Data?.Length ?? 0));
            if (outcome.Data is not { } data)
            {
                Keep(next.Entry);
                return;
            }

            // 変換できたものがあると分かってから、新しい ZIP を作り始める
            if (output == null)
            {
                output = new ZipArchive(new FileStream(tempPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 18), ZipArchiveMode.Create);
                foreach (var entry in kept)
                    CopyEntry(entry, output);
                kept.Clear();
            }
            var name = ZipOpener.Split(next.Entry.FullName).Folder + next.Item!.OutputName;
            using var stream = CreateEntry(output, next.Entry, name, next.Item.Rule.Output).Open();
            stream.Write(data.Span);
        }

        void Keep(ZipArchiveEntry entry)
        {
            if (output == null)
                kept.Add(entry);
            else
                CopyEntry(entry, output);
        }
    }

    private Task<ConvertOutcome> EnqueueEntry(ZipArchiveEntry entry, PlanItem item)
    {
        var input = ReadEntry(entry);
        // 無圧縮にする場合は、残しても展開したサイズになるため、それと比べる
        var compareSize = _config.StoreZip ? entry.Length : entry.CompressedLength;
        var completion = new TaskCompletionSource<ConvertOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Add(worker =>
        {
            ConvertOutcome outcome;
            Begin(item, worker);
            try
            {
                using (input)
                {
                    outcome = _token.IsCancellationRequested
                        ? new(ItemStatus.Pending)
                        : _converter.Convert(input, item.Rule, compareSize, _token);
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

    private static NativeBuffer ReadEntry(ZipArchiveEntry entry)
    {
        var buffer = new NativeBuffer(entry.Length);
        try
        {
            using var stream = entry.Open();
            stream.ReadExactly(buffer.Span);
            if (stream.ReadByte() >= 0 || Crc32.HashToUInt32(buffer.Span) != entry.Crc32)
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

    private ZipArchiveEntry CreateEntry(ZipArchive output, ZipArchiveEntry source, string name, ImageFormat? format)
    {
        // 圧縮済みの画像は、さらに圧縮してもほとんど小さくならない
        var compressed = format is ImageFormat.Jpeg or ImageFormat.Png or ImageFormat.WebP or ImageFormat.Avif or ImageFormat.Gif;
        var entry = output.CreateEntry(name, _config.StoreZip || compressed ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
        entry.LastWriteTime = source.LastWriteTime;
        entry.ExternalAttributes = source.ExternalAttributes;
        entry.Comment = source.Comment;
        return entry;
    }

    private void CopyEntry(ZipArchiveEntry source, ZipArchive output)
    {
        var entry = CreateEntry(output, source, source.FullName, ImageFormats.FromExtension(Path.GetExtension(source.Name)));
        using var from = source.Open();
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
            if (length != source.Length || crc.GetCurrentHashAsUInt32() != source.Crc32)
                throw new InvalidDataException($"{source.FullName} が壊れています");
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>元の ZIP を削除してもよいよう、作った ZIP を開けることを確かめる</summary>
    private static void VerifyZip(WorkUnit unit, string path)
    {
        using var archive = ZipOpener.Open(path);
        if (archive.Entries.Count != unit.EntryCount)
            throw new IOException("作り直した ZIP の中身が、元の ZIP と合いません");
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
