using IMChg.Common;
using IMChg.Config;
using IMChg.Imaging;

namespace IMChg.Conversion;

/// <summary>
/// 登録されたファイルとフォルダから、変換するものを調べる
/// </summary>
internal sealed class PlanBuilder
{
    private readonly AppConfig _config;
    private readonly CancellationToken _token;
    private readonly ConversionPlan _plan = new();
    private readonly Dictionary<ImageFormat, ConversionRule> _rules = [];
    private readonly Dictionary<string, NameScope> _folders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WorkUnit> _units = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _visitedFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _visitedFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(FileInfo File, string MoveSubfolder)> _archives = [];

    private PlanBuilder(AppConfig config, CancellationToken token)
    {
        _config = config;
        _token = token;
        foreach (var rule in config.Rules)
            _rules.TryAdd(rule.Input, rule);
    }

    public static ConversionPlan Build(IEnumerable<string> paths, AppConfig config, CancellationToken token)
        => new PlanBuilder(config, token).Build(paths);

    private ConversionPlan Build(IEnumerable<string> paths)
    {
        foreach (var path in paths.Order(NaturalStringComparer.Shared))
        {
            _token.ThrowIfCancellationRequested();
            try
            {
                if (Directory.Exists(path))
                    AddFolder(new DirectoryInfo(path), GetRootName(path));
                else if (new FileInfo(path) is { Exists: true } file)
                    AddFile(file, "");
                else
                    _plan.Errors.Add((path, "見つかりません"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _plan.Errors.Add((path, ex.Message));
            }
        }
        AddArchives();
        return _plan;
    }

    /// <summary>移動先に作るフォルダの名前。ドライブの場合は「C」のようにする</summary>
    private static string GetRootName(string path)
        => Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name
            ? name
            : string.Concat(path.Where(char.IsLetterOrDigit));

    private void AddFolder(DirectoryInfo folder, string moveSubfolder)
    {
        _token.ThrowIfCancellationRequested();
        if (!_visitedFolders.Add(folder.FullName))
            return;

        var subfolders = new List<DirectoryInfo>();
        try
        {
            foreach (var info in folder.EnumerateFileSystemInfos().OrderBy(x => x.Name, NaturalStringComparer.Shared))
            {
                if (info is FileInfo file)
                    AddFile(file, moveSubfolder);
                // リンクはたどらない（同じものを二重に変換したり、終わらなくなったりする）。OneDrive のフォルダはリンクではない
                else if (info is DirectoryInfo sub && _config.IncludeSubfolders && sub.LinkTarget == null)
                    subfolders.Add(sub);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _plan.Errors.Add((folder.FullName, ex.Message));
        }

        foreach (var sub in subfolders)
            AddFolder(sub, Path.Combine(moveSubfolder, sub.Name));
    }

    private void AddFile(FileInfo file, string moveSubfolder)
    {
        // 「._」は、macOS が付ける情報のファイルで、画像ではない
        if (file.Name.StartsWith("._") || !_visitedFiles.Add(file.FullName))
            return;

        if (ArchiveSource.GetKind(file.Name) != null)
        {
            if (_config.IncludeZip)
                _archives.Add((file, moveSubfolder));
            return;
        }
        if ((FindRule(file.Name) ?? FindRenameRule(file.Name)) is not { } rule)
            return;

        var folder = file.DirectoryName!;
        var scope = GetScope(folder);
        if (!_units.TryGetValue(folder, out var unit))
        {
            _units[folder] = unit = new WorkUnit(folder, isArchive: false);
            _plan.Units.Add(unit);
        }

        var renameOnly = FindRule(file.Name) == null;
        var replaces = !renameOnly && ReplacesSource(rule, file.Name);
        var item = new PlanItem(unit, scope, file.Name, file.Length, rule)
        {
            MoveSubfolder = moveSubfolder,
            ReplacesSource = replaces,
            IsRenameOnly = renameOnly,
            OutputName = replaces ? NameResolver.MakeUnique(file.Name, _config.Suffix, scope.Taken) : ""
        };
        unit.Items.Add(item);
        scope.Items.Add(item);
    }

    private ConversionRule? FindRule(string name)
        => ImageFormats.FromExtension(Path.GetExtension(name)) is { } format ? _rules.GetValueOrDefault(format) : null;

    /// <summary>変換はしないが、拡張子だけを揃える場合の、基準にするルール。同じ形式に出力するルールが複数ある場合は、先頭のものを使う</summary>
    private ConversionRule? FindRenameRule(string name)
    {
        var extension = Path.GetExtension(name);
        return _config.NormalizeExtensions && ImageFormats.FromExtension(extension) is { } format
            && _config.Rules.FirstOrDefault(x => x.Output == format) is { } rule
            && !rule.Extension.Equals(extension, StringComparison.OrdinalIgnoreCase)
                ? rule
                : null;
    }

    /// <summary>同じ形式で、拡張子も同じ場合は、変換後の名前が元のファイルと同じになる</summary>
    private static bool ReplacesSource(ConversionRule rule, string name)
        => rule.Input == rule.Output && Path.GetExtension(name).Equals(rule.Extension, StringComparison.OrdinalIgnoreCase);

    private NameScope GetScope(string folder)
    {
        if (!_folders.TryGetValue(folder, out var scope))
        {
            _folders[folder] = scope = new NameScope(folder);
            _plan.Scopes.Add(scope);
            foreach (var path in Directory.EnumerateFileSystemEntries(folder))
                scope.Taken.Add(Path.GetFileName(path));
        }
        return scope;
    }

    private void AddArchives()
    {
        // 名前の一覧を読むだけでも、数が多いと時間がかかるため、同時に調べる
        var results = new (WorkUnit? Unit, List<NameScope> Scopes, string? Error)[_archives.Count];
        Parallel.For(0, _archives.Count, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = _token }, i =>
        {
            try
            {
                var (unit, scopes) = ReadArchive(_archives[i].File, _archives[i].MoveSubfolder);
                results[i] = (unit, scopes, null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                results[i] = (null, [], ArchiveSource.Describe(ex, _archives[i].File.FullName));
            }
        });

        for (var i = 0; i < results.Length; i++)
        {
            var (unit, scopes, error) = results[i];
            var file = _archives[i].File;
            if (error != null)
                _plan.Errors.Add((file.FullName, error));
            if (unit == null)
                continue;
            unit.ArchiveOutputPath = Path.Combine(file.DirectoryName!, GetArchiveOutputName(file));
            _plan.Units.Add(unit);
            _plan.Scopes.AddRange(scopes);
        }
    }

    /// <summary>ZIP は、変換中は別の名前にする。7z と RAR は、拡張子が .zip に変わるため、重複する場合だけ別の名前にする</summary>
    private string GetArchiveOutputName(FileInfo file)
    {
        var taken = GetScope(file.DirectoryName!).Taken;
        if (ArchiveSource.CanRebuild(file.Name))
            return NameResolver.MakeUnique(file.Name, _config.Suffix, taken);
        var name = Path.ChangeExtension(file.Name, ".zip");
        return taken.Add(name) ? name : NameResolver.MakeUnique(name, _config.Suffix, taken);
    }

    /// <returns>変換するものがない場合、Unit は null</returns>
    private (WorkUnit? Unit, List<NameScope> Scopes) ReadArchive(FileInfo file, string moveSubfolder)
    {
        using var archive = ArchiveSource.Open(file.FullName);
        var unit = new WorkUnit(file.FullName, isArchive: true)
        {
            MoveSubfolder = moveSubfolder,
            EntryCount = archive.Items.Count,
            ArchiveSize = file.Length,
            SourceTime = file.LastWriteTimeUtc
        };
        var scopes = new Dictionary<string, NameScope>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < archive.Items.Count; i++)
        {
            var entry = archive.Items[i];
            var (folder, name) = ArchiveSource.Split(entry.FullName);
            if (name.Length == 0)
                continue;

            // 「/」と「\」が混ざっていても、同じフォルダとして扱う
            var key = folder.Replace('/', '\\');
            if (!scopes.TryGetValue(key, out var scope))
                scopes[key] = scope = new NameScope(Path.Combine(file.FullName, key.TrimStart('\\')));
            scope.Taken.Add(name);

            if (name.StartsWith("._") || (FindRule(name) ?? FindRenameRule(name)) is not { } rule)
                continue;
            var renameOnly = FindRule(name) == null;
            var replaces = !renameOnly && ReplacesSource(rule, name);
            var item = new PlanItem(unit, scope, name, entry.Length, rule)
            {
                EntryIndex = i,
                ReplacesSource = replaces,
                IsRenameOnly = renameOnly,
                OutputName = replaces ? name : ""
            };
            unit.Items.Add(item);
            scope.Items.Add(item);
        }

        // 拡張子を揃えるためだけに、圧縮ファイルを作り直すことはしない
        if (unit.Items.All(x => x.IsRenameOnly))
            return (null, []);
        if (archive.Problem is { } problem)
            throw new NotSupportedException(problem);
        return (unit, [.. scopes.Values.Where(x => x.Items.Count > 0)]);
    }
}
