using IMChg.Common;

namespace IMChg.Conversion;

public enum OriginalAction
{
    /// <summary>削除しない</summary>
    Keep,
    Delete,
    Move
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
        if (action == OriginalAction.Keep)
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
