using IMChg.Common;

namespace IMChg.Conversion;

public enum OriginalAction
{
    /// <summary>削除しない</summary>
    Keep,
    Delete,
    Move,

    /// <summary>変換を取り消す（<see cref="OriginalFiles.Undo"/>）</summary>
    Undo
}

/// <summary>
/// 変換が終わった後の、変換前のファイルの処理
/// </summary>
internal static class OriginalFiles
{
    private sealed record Target(
        string Source, string Output, long SourceSize, DateTime SourceTime, long OutputSize, string MoveSubfolder, bool Replaces, Action<string> SetOutput);

    public sealed record Result(int Done, List<(string Path, string Message)> Errors);

    private static List<Target> GetTargets(ConversionResult result)
    {
        var targets = new List<Target>();
        foreach (var unit in result.Plan.Units)
        {
            if (unit.IsArchive)
            {
                if (unit.Status == ItemStatus.Converted)
                {
                    targets.Add(new(unit.Path, unit.ArchiveOutputPath, unit.ArchiveSize, unit.SourceTime, unit.ArchiveOutputSize, unit.MoveSubfolder, ArchiveSource.CanRebuild(unit.Path),
                        x => unit.ArchiveOutputPath = x));
                }
            }
            else
            {
                targets.AddRange(unit.Items.Where(x => x.Status == ItemStatus.Converted).Select(item => new Target(
                    item.SourcePath, item.OutputPath, item.Size, item.SourceTime, item.OutputSize, item.MoveSubfolder, item.ReplacesSource,
                    x => item.OutputName = Path.GetFileName(x))));
            }
        }
        return targets;
    }

    /// <summary>変換できた、元のファイルの数とサイズ</summary>
    public static (int Count, long Size) Count(ConversionResult result)
    {
        var targets = GetTargets(result);
        return (targets.Count, targets.Sum(x => x.SourceSize));
    }

    /// <param name="progress">処理した数と、全体の数</param>
    public static Result Process(ConversionResult result, OriginalAction action, string moveFolder, bool useRecycleBin, IProgress<(int, int)>? progress = null)
    {
        var errors = new List<(string, string)>();
        if (action is OriginalAction.Keep or OriginalAction.Undo)
            return new(0, errors);

        var all = GetTargets(result);
        var (done, processed) = (0, 0);
        foreach (var chunk in all.Chunk(action == OriginalAction.Delete && useRecycleBin ? 500 : 50))
        {
            var targets = new List<Target>();
            foreach (var target in chunk)
            {
                if (Check(target) is { } error)
                    errors.Add((target.Source, error));
                else
                    targets.Add(target);
            }

            if (action == OriginalAction.Delete && useRecycleBin)
                RecycleBin.Send([.. targets.Select(x => x.Source)]);

            foreach (var target in targets)
            {
                try
                {
                    if (action == OriginalAction.Move)
                        Move(target, moveFolder);
                    else if (!useRecycleBin)
                        File.Delete(target.Source);

                    if (File.Exists(target.Source))
                    {
                        errors.Add((target.Source, "削除できませんでした"));
                        continue;
                    }

                    done++;
                    if (target.Replaces)
                    {
                        File.Move(target.Output, target.Source);
                        target.SetOutput(target.Source);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    errors.Add((target.Source, ex.Message));
                }
            }
            processed += chunk.Length;
            progress?.Report((processed, all.Count));
        }
        return new(done, errors);
    }

    /// <summary>圧縮ファイルの外で、すでにあるファイルを置き換える画像。変換できたものだけ</summary>
    public static IEnumerable<PlanItem> GetUpdates(ConversionResult result)
        => result.Plan.Units.Where(x => !x.IsArchive).SelectMany(x => x.Items)
            .Where(x => x.UpdatesExisting && !x.IsUpdated && x.Status is (ItemStatus.Converted or ItemStatus.Renamed));

    /// <summary>
    /// すでにあるファイルを、変換したもので置き換える。置き換えられなかったものは、変換中の名前のまま残す。
    /// <see cref="Process"/> より先に行う
    /// </summary>
    public static Result ApplyUpdates(ConversionResult result, bool useRecycleBin, IProgress<(int, int)>? progress = null)
    {
        var errors = new List<(string, string)>();
        var all = GetUpdates(result).ToList();
        var (done, processed) = (0, 0);
        foreach (var chunk in all.Chunk(useRecycleBin ? 500 : 50))
        {
            var items = new List<(PlanItem Item, string Path)>();
            foreach (var item in chunk)
            {
                var path = Path.Combine(item.Scope.Folder, item.DefaultOutputName);
                var (existing, output) = (new FileInfo(path), new FileInfo(item.OutputPath));
                if (!output.Exists || output.Length != item.OutputSize)
                    errors.Add((path, "変換後のファイルを確認できないため、更新しませんでした"));
                else if (existing.Exists && (existing.Length, existing.LastWriteTimeUtc) != item.Existing)
                    errors.Add((path, $"変換を始めた後に変更されたため、更新しませんでした。変換したものは {item.OutputName} に残しました"));
                else
                    items.Add((item, path));
            }

            if (useRecycleBin)
                RecycleBin.Send([.. items.Select(x => x.Path).Where(File.Exists)]);

            foreach (var (item, path) in items)
            {
                try
                {
                    // ごみ箱に移せなかったものは、上書きせずにエラーにする
                    File.Move(item.OutputPath, path, overwrite: !useRecycleBin);
                    item.OutputName = item.DefaultOutputName;
                    item.IsUpdated = true;
                    done++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    errors.Add((path, $"更新できませんでした。変換したものは {item.OutputName} に残しました（{ex.Message}）"));
                }
            }
            processed += chunk.Length;
            progress?.Report((processed, all.Count));
        }
        return new(done, errors);
    }

    /// <summary>圧縮ファイルの外で、拡張子だけを変えた画像</summary>
    public static IEnumerable<PlanItem> GetRenamed(ConversionResult result)
        => result.Plan.Units.Where(x => !x.IsArchive).SelectMany(x => x.Items).Where(x => x.Status == ItemStatus.Renamed);

    /// <summary>
    /// 変換を取り消す。変換後のファイルを削除し、拡張子を変えた画像は元の名前に戻す。
    /// 変換前のファイルを処理する前だけ使える
    /// </summary>
    public static Result Undo(ConversionResult result, IProgress<(int, int)>? progress = null)
    {
        var errors = new List<(string, string)>();
        var (targets, renamed) = (GetTargets(result), GetRenamed(result).ToList());
        var (done, processed, total) = (0, 0, targets.Count + renamed.Count);

        void Run(string path, Func<string?> action)
        {
            try
            {
                if (action() is { } error)
                    errors.Add((path, error));
                else
                    done++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add((path, ex.Message));
            }
            if (++processed % 50 == 0 || processed == total)
                progress?.Report((processed, total));
        }

        foreach (var target in targets)
        {
            Run(target.Output, () =>
            {
                // 画像が失われないよう、変換前のファイルが残っている場合だけ削除する
                var (source, output) = (new FileInfo(target.Source), new FileInfo(target.Output));
                if (!source.Exists || source.Length != target.SourceSize || source.LastWriteTimeUtc != target.SourceTime)
                    return "変換前のファイルがないか、変更されているため、変換後のファイルを残しました";
                if (!output.Exists)
                    return null;
                if (output.Length != target.OutputSize)
                    return "変換した後に変更されたため、残しました";
                output.Delete();
                return null;
            });
        }
        foreach (var item in renamed)
        {
            Run(item.OutputPath, () =>
            {
                File.Move(item.OutputPath, item.SourcePath);
                return null;
            });
        }
        return new(done, errors);
    }

    /// <summary>変換後のファイルがあり、元のファイルが変換した後に変わっていないことを確かめる</summary>
    private static string? Check(Target target)
    {
        var (source, output) = (new FileInfo(target.Source), new FileInfo(target.Output));
        if (!source.Exists)
            return "見つかりません";
        if (!output.Exists || output.Length != target.OutputSize)
            return "変換後のファイルを確認できないため、残しました";
        if (source.Length != target.SourceSize || source.LastWriteTimeUtc != target.SourceTime)
            return "変換した後に変更されたため、残しました";
        return null;
    }

    private static void Move(Target target, string moveFolder)
    {
        var folder = Path.Combine(moveFolder, target.MoveSubfolder);
        Directory.CreateDirectory(folder);
        var name = Path.GetFileName(target.Source);
        var path = Path.Combine(folder, name);
        for (var i = 2; File.Exists(path) || Directory.Exists(path); i++)
            path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}");
        File.Move(target.Source, path);
    }
}
