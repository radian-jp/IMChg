using IMChg.Imaging;

namespace IMChg.Conversion;

public enum ItemStatus
{
    /// <summary>まだ処理していない（中断した場合を含む）</summary>
    Pending,
    Converted,

    /// <summary>中身はそのままで、拡張子だけを変えた</summary>
    Renamed,
    NotSmaller,
    Skipped,
    Failed
}

/// <summary>変換する画像 1 件</summary>
internal sealed class PlanItem(WorkUnit unit, NameScope scope, string sourceName, long size, ConversionRule rule)
{
    public WorkUnit Unit { get; } = unit;

    /// <summary>出力する場所（ディスクのフォルダか、圧縮ファイルの中のフォルダ）</summary>
    public NameScope Scope { get; } = scope;

    public string SourceName { get; } = sourceName;

    /// <summary>画面と変換結果に表示する名前</summary>
    public string DisplayName => Unit.IsDocument ? $"{EntryIndex + 1} ページ" : SourceName;

    /// <summary>PDF のページでは、ファイルのサイズをページ数で割った値（進行状況の計算に使う）</summary>
    public long Size { get; } = size;
    public ConversionRule Rule { get; } = rule;

    /// <summary>圧縮ファイルの中の項目の番号（PDF では、0 から始まるページの番号）</summary>
    public int EntryIndex { get; init; } = -1;

    /// <summary>「別フォルダに移動」で再現する、登録したフォルダからの相対パス</summary>
    public string MoveSubfolder { get; init; } = "";

    /// <summary>重複がない場合の、出力するファイル名</summary>
    public string DefaultOutputName => Path.GetFileNameWithoutExtension(SourceName) + Rule.Extension;

    /// <summary>変換後の名前が重複し、同じ画像とみられるファイルの名前。ない場合は null（<see cref="DuplicateFinder"/> が付ける）</summary>
    public string? SameAs { get; set; }

    /// <summary>
    /// すでにある、<see cref="DefaultOutputName"/> のファイルを、変換したもので置き換える。フォルダのファイルでは、変換中は
    /// <see cref="OutputName"/> に別の名前を使い、取り消せる間は置き換えない（<see cref="OriginalFiles.ApplyUpdates"/>）。
    /// 圧縮ファイルの中では、新しい ZIP に古いほうを入れない
    /// </summary>
    public bool UpdatesExisting { get; set; }

    /// <summary>置き換えると決めたときの、すでにあるファイルのサイズと更新日時</summary>
    public (long Size, DateTime Time) Existing { get; set; }

    /// <summary>出力するファイル名</summary>
    public string OutputName { get; set; } = "";

    /// <summary>
    /// 同じ形式での圧縮し直しで、元のファイルと同じ名前になる。変換中は <see cref="OutputName"/> に別の名前を使い、
    /// 元のファイルを削除か移動したときに、元の名前に直す
    /// </summary>
    public bool ReplacesSource { get; init; }

    /// <summary>変換せず、拡張子だけを変える。<see cref="Rule"/> は、揃える拡張子を決めるルール</summary>
    public bool IsRenameOnly { get; init; }

    public string SourcePath => Path.Combine(Scope.Folder, SourceName);
    public string OutputPath => Path.Combine(Scope.Folder, OutputName);

    // 結果
    public ItemStatus Status { get; set; }
    public string Message { get; set; } = "";
    public long OutputSize { get; set; }

    /// <summary>読み取ったときの、元のファイルの更新日時</summary>
    public DateTime SourceTime { get; set; }

    /// <summary>すでにあるファイルを置き換え終わった</summary>
    public bool IsUpdated { get; set; }
}

public enum UnitState
{
    Waiting,
    Running,
    Done
}

/// <summary>進行状況と結果を表示する単位。フォルダ 1 つか、圧縮ファイル（ZIP、7z、RAR）か PDF 1 つ</summary>
internal sealed class WorkUnit(string path, bool isArchive)
{
    public string Path { get; } = path;
    public bool IsArchive { get; } = isArchive;

    /// <summary>PDF。ページを項目とする圧縮ファイルとして扱う（<see cref="IsArchive"/> も true）</summary>
    public bool IsDocument { get; init; }
    public List<PlanItem> Items { get; } = [];

    /// <summary>圧縮ファイルの場合の、作り直した ZIP のパス</summary>
    public string ArchiveOutputPath { get; set; } = "";
    public string MoveSubfolder { get; init; } = "";
    public int EntryCount { get; set; }

    /// <summary>変換したもので置き換えたため、新しい ZIP に入れなかった項目の数</summary>
    public int ReplacedCount { get; set; }
    public long ArchiveSize { get; set; }

    public int DoneCount;
    public volatile UnitState State;

    // 圧縮ファイルの結果
    public ItemStatus Status { get; set; }
    public string Message { get; set; } = "";
    public long ArchiveOutputSize { get; set; }
    public DateTime SourceTime { get; set; }
}

/// <summary>ファイル名が重複してはいけない範囲</summary>
internal sealed class NameScope(string folder)
{
    public string Folder { get; } = folder;

    /// <summary>すでにある名前と、変換中に使う別の名前</summary>
    public HashSet<string> Taken { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<PlanItem> Items { get; } = [];

    /// <summary>圧縮ファイルの中のフォルダの場合の、すでにあるファイルの名前。ディスクのフォルダでは null</summary>
    public HashSet<string>? Files { get; init; }

    public bool HasFile(string name) => Files?.Contains(name) ?? File.Exists(Path.Combine(Folder, name));
}

internal sealed class ConversionPlan
{
    public List<WorkUnit> Units { get; } = [];
    public List<NameScope> Scopes { get; } = [];

    /// <summary>調べられなかったフォルダと圧縮ファイル</summary>
    public List<(string Path, string Message)> Errors { get; } = [];

    public int ItemCount => Units.Sum(x => x.Items.Count);

    /// <summary>スキップする前の、すべての項目</summary>
    private List<(WorkUnit Unit, List<PlanItem> Items)>? _all;

    /// <summary>名前が重複したものの一部を、変換しないことにする。変換が終わったら <see cref="RestoreSkipped"/> で戻す</summary>
    public void Skip(IReadOnlySet<PlanItem> items)
    {
        _all = [.. Units.Select(x => (x, x.Items.ToList()))];
        foreach (var item in items)
        {
            item.Status = ItemStatus.Skipped;
            item.Message = item.SameAs != null
                ? $"{item.SameAs} と同じ画像とみられるため、スキップしました"
                : "変換後の名前が重複するため、スキップしました";
        }
        foreach (var unit in Units)
            unit.Items.RemoveAll(items.Contains);
        Units.RemoveAll(x => x.Items.Count == 0);
    }

    /// <summary>スキップしたものも結果に表示するため、元に戻す</summary>
    public void RestoreSkipped()
    {
        if (_all == null)
            return;
        Units.Clear();
        foreach (var (unit, items) in _all)
        {
            unit.Items.Clear();
            unit.Items.AddRange(items);
            Units.Add(unit);
        }
        _all = null;
    }
}
