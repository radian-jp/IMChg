using IMChg.Common;
using IMChg.Imaging;

namespace IMChg.Conversion;

/// <summary>
/// 変換後のファイル名を決め、重複を調べる
/// </summary>
internal static class NameResolver
{
    /// <summary>
    /// 変換後の名前を付ける。重複するものには、付加する名前を付けた案を付けて返す。
    /// </summary>
    public static List<PlanItem> Assign(ConversionPlan plan, string suffix)
    {
        var conflicts = new List<PlanItem>();
        foreach (var scope in plan.Scopes)
        {
            var items = scope.Items.Where(x => !x.ReplacesSource).OrderBy(x => x.SourceName, NaturalStringComparer.Shared).ToList();
            foreach (var item in items)
                item.OutputName = item.DefaultOutputName;

            var counts = CountNames(items);
            var used = new HashSet<string>(scope.Taken, StringComparer.OrdinalIgnoreCase);

            // 重複しないものの名前を先に確保し、付加した名前とぶつからないようにする
            foreach (var item in items.Where(x => counts[x.OutputName] == 1 && !scope.Taken.Contains(x.OutputName)))
                used.Add(item.OutputName);
            foreach (var item in items.Where(x => counts[x.OutputName] > 1 || scope.Taken.Contains(x.OutputName)))
            {
                conflicts.Add(item);
                if (!used.Add(item.OutputName))
                    item.OutputName = MakeUnique(item.OutputName, suffix, used);
            }
        }
        return conflicts;
    }

    /// <summary>付加する名前を付けて、まだない名前を作り、<paramref name="used"/> に加える</summary>
    public static string MakeUnique(string name, string suffix, HashSet<string> used)
    {
        var (stem, extension) = (Path.GetFileNameWithoutExtension(name), Path.GetExtension(name));
        for (var i = 1; ; i++)
        {
            var candidate = stem + suffix + (i == 1 ? "" : $"({i})") + extension;
            if (used.Add(candidate))
                return candidate;
        }
    }

    /// <summary>すでにあるファイルを、変換したもので置き換えられるか調べる</summary>
    /// <returns>置き換えられない理由。置き換えられる場合は null</returns>
    public static string? CheckUpdate(PlanItem item, IReadOnlySet<string> sources)
    {
        if (!item.Scope.HasFile(item.DefaultOutputName))
            return "更新するファイルがありません";
        // 変換前のファイルを、別の変換の結果で置き換えないようにする
        return sources.Contains(item.DefaultOutputName) ? $"{item.DefaultOutputName} も変換するため、更新できません" : null;
    }

    /// <summary>
    /// 置き換えるもの（<see cref="PlanItem.UpdatesExisting"/>）の、変換中に使う名前を決める。ほかの名前が決まってから呼び出す
    /// </summary>
    public static void PrepareUpdates(ConversionPlan plan, string suffix)
    {
        foreach (var scope in plan.Units.SelectMany(x => x.Items).Where(x => x.UpdatesExisting).GroupBy(x => x.Scope))
        {
            var used = new HashSet<string>(scope.Key.Taken, StringComparer.OrdinalIgnoreCase);
            used.UnionWith(scope.Key.Items.Where(x => !x.UpdatesExisting).Select(x => x.OutputName));
            foreach (var item in scope)
            {
                item.OutputName = item.DefaultOutputName;
                if (item.Unit.IsArchive)
                    continue;
                var file = new FileInfo(item.OutputPath);
                if (file.Exists)
                    item.Existing = (file.Length, file.LastWriteTimeUtc);
                item.OutputName = MakeUnique(item.DefaultOutputName, suffix, used);
            }
        }
    }

    /// <returns>問題がある項目と、その理由</returns>
    public static Dictionary<PlanItem, string> Validate(NameScope scope, IReadOnlySet<PlanItem> excluded)
    {
        var errors = new Dictionary<PlanItem, string>();
        foreach (var group in scope.Items.Where(x => x.UpdatesExisting && !excluded.Contains(x)).GroupBy(x => x.DefaultOutputName, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() > 1)
            {
                foreach (var item in group)
                    errors[item] = "同じファイルを更新するものが、ほかにもあります";
            }
        }

        var items = scope.Items.Where(x => !x.ReplacesSource && !x.UpdatesExisting && !excluded.Contains(x)).ToList();
        var counts = CountNames(items);
        foreach (var item in items)
        {
            var name = item.OutputName;
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                errors[item] = "使えない文字があります";
            else if (Path.GetFileNameWithoutExtension(name).Trim().Length == 0)
                errors[item] = "名前を入力してください";
            else if (!item.Rule.Output.Extensions().Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase))
                errors[item] = $"拡張子を {item.Rule.Extension} にしてください";
            else if (scope.Taken.Contains(name))
                errors[item] = "同じ名前のファイルがあります";
            else if (counts[name] > 1)
                errors[item] = "ほかの変換後の名前と重複しています";
        }
        return errors;
    }

    private static Dictionary<string, int> CountNames(List<PlanItem> items)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
            counts[item.OutputName] = counts.GetValueOrDefault(item.OutputName) + 1;
        return counts;
    }
}
