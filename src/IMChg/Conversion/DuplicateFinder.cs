using IMChg.Common;
using IMChg.Imaging;
using System.Collections.Concurrent;

namespace IMChg.Conversion;

/// <summary>
/// 変換後の名前が重複したものの中から、同じ画像とみられるものを探す
/// </summary>
internal sealed class DuplicateFinder
{
    /// <param name="Path">ファイルか、圧縮ファイルのパス</param>
    /// <param name="Index">圧縮ファイルの中の項目の番号。ファイルの場合は -1</param>
    private readonly record struct Source(string Path, int Index);

    /// <param name="Name">重複した名前</param>
    /// <param name="Existing">すでにあるファイル。ない場合は null</param>
    private sealed record Group(string Name, Source? Existing, List<PlanItem> Items);

    private readonly ConcurrentDictionary<Source, ImageSignature> _signatures = new();
    private readonly MemoryGate _gate = MemoryGate.CreateDefault();
    private readonly SemaphoreSlim _slots;
    private readonly IProgress<int>? _progress;
    private readonly CancellationToken _token;
    private int _count;

    private DuplicateFinder(int threads, IProgress<int>? progress, CancellationToken token)
        => (_slots, _progress, _token) = (new(threads), progress, token);

    /// <summary>
    /// 同じ名前になる、すでにあるファイルか、先に変換するものと見比べ、同じ画像とみられるものに <see cref="PlanItem.SameAs"/> を付ける。
    /// </summary>
    /// <param name="conflicts"><see cref="NameResolver.Assign"/> が返したもの</param>
    /// <param name="progress">調べた画像の数</param>
    public static void Find(List<PlanItem> conflicts, int threads, IProgress<int>? progress, CancellationToken token)
        => new DuplicateFinder(threads, progress, token).Find(conflicts);

    private void Find(List<PlanItem> conflicts)
    {
        var groups = new List<Group>();
        var tasks = new List<Task>();
        try
        {
            foreach (var unit in conflicts.GroupBy(x => x.Unit.IsArchive ? x.Unit : null))
            {
                var names = unit.GroupBy(x => (x.Scope, x.DefaultOutputName.ToUpperInvariant())).Select(x => x.ToList());
                if (unit.Key is { } archive)
                    ReadArchive(archive, names, groups, tasks);
                else
                    ReadFiles(names, groups, tasks);
            }
        }
        finally
        {
            // 中断した場合も、調べているものが終わるのを待つ
            Task.WhenAll(tasks).ContinueWith(_ => { }, TaskScheduler.Default).Wait();
        }
        _token.ThrowIfCancellationRequested();

        foreach (var group in groups)
            Compare(group);
    }

    private void Compare(Group group)
    {
        var known = new List<(string Name, ImageSignature Signature)>();
        if (group.Existing is { } existing && _signatures.TryGetValue(existing, out var signature))
            known.Add((group.Name, signature));
        foreach (var item in group.Items)
        {
            if (!_signatures.TryGetValue(GetSource(item), out signature))
                continue;
            item.SameAs = known.FirstOrDefault(x => x.Signature.IsSimilar(signature)).Name;
            if (item.SameAs == null)
                known.Add((item.SourceName, signature));
        }
    }

    private static Source GetSource(PlanItem item)
        => item.Unit.IsArchive ? new(item.Unit.Path, item.EntryIndex) : new(item.SourcePath, -1);

    private static HashSet<Source> GetSources(IEnumerable<Group> groups)
        => [.. groups.SelectMany(x => x.Items.Select(GetSource).Concat(x.Existing is { } existing ? [existing] : []))];

    private void ReadFiles(IEnumerable<List<PlanItem>> names, List<Group> groups, List<Task> tasks)
    {
        var added = new List<Group>();
        foreach (var items in names)
        {
            var path = Path.Combine(items[0].Scope.Folder, items[0].DefaultOutputName);
            added.Add(new(items[0].DefaultOutputName, File.Exists(path) ? new(path, -1) : null, items));
        }
        groups.AddRange(added);
        foreach (var source in GetSources(added))
            Add(source, () => NativeBuffer.ReadFile(source.Path), tasks);
    }

    private void ReadArchive(WorkUnit unit, IEnumerable<List<PlanItem>> names, List<Group> groups, List<Task> tasks)
    {
        try
        {
            using var archive = ArchiveSource.Open(unit.Path);
            var indexes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in archive.Items)
                indexes.TryAdd(entry.FullName.Replace('/', '\\'), entry.Index);

            var added = new List<Group>();
            foreach (var items in names)
            {
                var folder = ArchiveSource.Split(archive.Items[items[0].EntryIndex].FullName).Folder;
                var exists = indexes.TryGetValue((folder + items[0].DefaultOutputName).Replace('/', '\\'), out var index);
                added.Add(new(items[0].DefaultOutputName, exists ? new(unit.Path, index) : null, items));
            }
            groups.AddRange(added);

            // 7z と RAR は、前から順に 1 回だけ読める
            var sources = GetSources(added);
            foreach (var entry in archive.Read())
            {
                _token.ThrowIfCancellationRequested();
                if (!sources.Remove(new(unit.Path, entry.Index)))
                    continue;
                var data = ConversionEngine.ReadEntry(archive, entry);
                Add(new(unit.Path, entry.Index), () => data, tasks, data);
                if (sources.Count == 0)
                    break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 比べられなくても変換はできる。壊れている場合は、変換するときに分かる
            Logger.Shared.Info($"重複した画像を比べられませんでした。{unit.Path}: {ex.Message}");
        }
    }

    /// <summary>空くのを待ってから、別のスレッドで特徴を調べる</summary>
    /// <param name="read">中身を読む処理</param>
    /// <param name="canceled">中断して調べなかった場合に、解放するもの</param>
    private void Add(Source source, Func<NativeBuffer> read, List<Task> tasks, NativeBuffer? canceled = null)
    {
        try
        {
            _slots.Wait(_token);
        }
        catch (OperationCanceledException)
        {
            canceled?.Dispose();
            throw;
        }
        tasks.Add(Task.Run(() =>
        {
            try
            {
                using var input = read();
                _signatures[source] = new(input, _gate, _token);
                _progress?.Report(Interlocked.Increment(ref _count));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                // 読み取れないものは、比べない
            }
            finally
            {
                _slots.Release();
            }
        }));
    }
}
