using Avalonia.Controls;
using Avalonia.Interactivity;
using IMChg.Config;
using IMChg.Conversion;
using System.ComponentModel;
using NameScope = IMChg.Conversion.NameScope;

namespace IMChg.Views;

/// <summary>名前が重複したものの処理</summary>
public enum ConflictAction
{
    /// <summary>名前を変えて変換する</summary>
    Rename,

    /// <summary>すでにあるファイルを、変換したもので置き換える</summary>
    Update,

    /// <summary>変換しない</summary>
    Skip
}

/// <summary>ファイル名の編集画面の 1 行</summary>
public sealed class NameRow : INotifyPropertyChanged
{
    private readonly Action<NameRow> _changed;

    /// <param name="updateError">「更新」を選べない理由。選べる場合は null</param>
    internal NameRow(PlanItem item, string? updateError, Action<NameRow> changed)
    {
        Item = item;
        CanUpdate = updateError == null;
        UpdateTip = updateError ?? $"すでにある {item.DefaultOutputName} を、変換したもので置き換えます";
        _changed = changed;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal PlanItem Item { get; }

    /// <summary>名前に問題がない場合に表示する、同じ画像とみられるファイル</summary>
    public string Note => Error.Length == 0 && Item.SameAs is { } name ? $"{name} と同じ画像の可能性" : "";
    public string SourceName => Item.SourceName;
    public string Folder => Item.Scope.Folder;

    public bool CanUpdate { get; }
    public string UpdateTip { get; }

    public string OutputName
    {
        get => IsUpdate ? Item.DefaultOutputName : Item.OutputName;
        set
        {
            value ??= "";
            if (!IsRename || Item.OutputName == value)
                return;
            Item.OutputName = value;
            PropertyChanged?.Invoke(this, new(nameof(OutputName)));
            _changed(this);
        }
    }

    public bool IsRename => Action == ConflictAction.Rename;
    public bool IsUpdate => Action == ConflictAction.Update;
    public bool IsSkip => Action == ConflictAction.Skip;

    public ConflictAction Action
    {
        get;
        set
        {
            if (field == value || (value == ConflictAction.Update && !CanUpdate))
                return;
            field = value;
            Item.UpdatesExisting = IsUpdate;
            foreach (var name in new[] { nameof(IsRename), nameof(IsUpdate), nameof(IsSkip), nameof(OutputName) })
                PropertyChanged?.Invoke(this, new(name));
            _changed(this);
        }
    }

    public string Error
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(Error)));
            PropertyChanged?.Invoke(this, new(nameof(Note)));
        }
    } = "";

    internal void Refresh() => PropertyChanged?.Invoke(this, new(nameof(OutputName)));
}

/// <summary>
/// 変換後のファイル名が重複したときに、名前を変えるか、すでにあるファイルを更新するか、スキップするかを選ぶ画面。変換する場合は true を返す
/// </summary>
public partial class WindowNames : Window
{
    private readonly ConversionPlan _plan = new();
    private readonly List<NameRow> _rows = [];
    private readonly ILookup<NameScope, NameRow> _rowsByScope = Array.Empty<NameRow>().ToLookup(x => x.Item.Scope);
    private readonly HashSet<PlanItem> _excluded = [];

    /// <summary>重複していないものも含む、問題がある項目の数（場所ごと）</summary>
    private readonly Dictionary<NameScope, int> _errorCounts = [];

    private bool _isUpdating;

    /// <summary>デザイン画面用</summary>
    public WindowNames() => InitializeComponent();

    internal WindowNames(ConversionPlan plan, List<PlanItem> conflicts, string suffix) : this()
    {
        _plan = plan;
        var sources = conflicts.Select(x => x.Scope).Distinct()
            .ToDictionary(x => x, x => x.Items.Select(y => y.SourceName).ToHashSet(StringComparer.OrdinalIgnoreCase));
        _rows = [.. conflicts.Select(x => new NameRow(x, NameResolver.CheckUpdate(x, sources[x.Scope]), OnRowChanged))];
        _rowsByScope = _rows.ToLookup(x => x.Item.Scope);
        suffixBox.Text = suffix;
        _isUpdating = true;
        foreach (var row in _rows.Where(x => x.Item.SameAs != null))
            row.Action = ConflictAction.Skip;
        _isUpdating = false;
        var same = _excluded.Count;
        messageText.Text = $"変換後のファイル名が、すでにあるファイルか、ほかの変換後のファイルと重複しています（{conflicts.Count:#,0} 件）。" +
            (same > 0 ? $"同じ画像とみられる {same:#,0} 件は、スキップを選んであります。" : "") +
            "リネームするものには、重複しない名前を入れてあります。必要なら直してください。";
        grid.ItemsSource = _rows;
        foreach (var scope in _rowsByScope)
            Validate(scope.Key);
        UpdateErrors();
    }

    internal IReadOnlyList<NameRow> Rows => _rows;
    internal bool CanConvert => okButton.IsEnabled;

    private void OnRowChanged(NameRow row)
    {
        if (row.IsSkip)
            _excluded.Add(row.Item);
        else
            _excluded.Remove(row.Item);
        if (_isUpdating)
            return;
        Validate(row.Item.Scope);
        UpdateErrors();
    }

    private void Validate(NameScope scope)
    {
        var errors = NameResolver.Validate(scope, _excluded);
        foreach (var row in _rowsByScope[scope])
            row.Error = errors.GetValueOrDefault(row.Item, "");
        _errorCounts[scope] = errors.Count;
    }

    private void UpdateErrors()
    {
        var count = _errorCounts.Values.Sum();
        errorText.Text = count > 0 ? $"直す必要があるものが {count:#,0} 件あります" : "";
        okButton.IsEnabled = count == 0;
    }

    /// <summary>ラジオボタン。行が使い回されるときに、前の行の値を書き換えないよう、押したときだけ反映する</summary>
    private void OnRenameClick(object? sender, RoutedEventArgs e) => SetAction(sender, ConflictAction.Rename);

    private void OnUpdateClick(object? sender, RoutedEventArgs e) => SetAction(sender, ConflictAction.Update);

    private void OnSkipClick(object? sender, RoutedEventArgs e) => SetAction(sender, ConflictAction.Skip);

    private static void SetAction(object? sender, ConflictAction action)
    {
        if (sender is Control { DataContext: NameRow row })
            row.Action = action;
    }

    private void OnRenameAllClick(object? sender, RoutedEventArgs e) => SetAll(_rows, ConflictAction.Rename);

    /// <summary>更新できるものだけを変える。同じファイルを更新するものが複数ある場合は、最初の 1 つだけにする</summary>
    private void OnUpdateAllClick(object? sender, RoutedEventArgs e)
        => SetAll(_rows.Where(x => x.CanUpdate).DistinctBy(x => (x.Item.Scope, x.Item.DefaultOutputName.ToUpperInvariant())), ConflictAction.Update);

    private void OnSkipAllClick(object? sender, RoutedEventArgs e) => SetAll(_rows, ConflictAction.Skip);

    private void SetAll(IEnumerable<NameRow> rows, ConflictAction action)
    {
        // 1 行ずつ確かめると、件数の 2 乗で遅くなるため、まとめて確かめる
        _isUpdating = true;
        foreach (var row in rows)
            row.Action = action;
        _isUpdating = false;
        foreach (var scope in _rowsByScope)
            Validate(scope.Key);
        UpdateErrors();
    }

    private void OnApplySuffixClick(object? sender, RoutedEventArgs e)
    {
        if (!AppConfig.IsValidSuffix(suffixBox.Text))
        {
            errorText.Text = "付加する名前が空か、ファイル名に使えない文字があります";
            return;
        }
        NameResolver.Assign(_plan, suffixBox.Text!);
        foreach (var row in _rows)
            row.Refresh();
        foreach (var scope in _rowsByScope)
            Validate(scope.Key);
        UpdateErrors();
    }

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        _plan.Skip(_excluded);
        Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
