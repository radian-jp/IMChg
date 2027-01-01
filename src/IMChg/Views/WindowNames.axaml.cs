using Avalonia.Controls;
using Avalonia.Interactivity;
using IMChg.Config;
using IMChg.Conversion;
using System.ComponentModel;
using NameScope = IMChg.Conversion.NameScope;

namespace IMChg.Views;

/// <summary>ファイル名の編集画面の 1 行</summary>
public sealed class NameRow : INotifyPropertyChanged
{
    private readonly Action<NameRow> _changed;

    internal NameRow(PlanItem item, Action<NameRow> changed)
    {
        Item = item;
        _changed = changed;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal PlanItem Item { get; }
    public string SourceName => Item.SourceName;
    public string Folder => Item.Scope.Folder;

    public string OutputName
    {
        get => Item.OutputName;
        set
        {
            value ??= "";
            if (Item.OutputName == value)
                return;
            Item.OutputName = value;
            PropertyChanged?.Invoke(this, new(nameof(OutputName)));
            _changed(this);
        }
    }

    public bool IsIncluded
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(IsIncluded)));
            _changed(this);
        }
    } = true;

    public string Error
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(Error)));
        }
    } = "";

    internal void Refresh() => PropertyChanged?.Invoke(this, new(nameof(OutputName)));
}

/// <summary>
/// 変換後のファイル名が重複したときに、名前を直す画面。変換する場合は true を返す
/// </summary>
public partial class WindowNames : Window
{
    private readonly ConversionPlan _plan = new();
    private readonly List<NameRow> _rows = [];
    private readonly ILookup<NameScope, NameRow> _rowsByScope = Array.Empty<NameRow>().ToLookup(x => x.Item.Scope);
    private readonly HashSet<PlanItem> _excluded = [];

    /// <summary>重複していないものも含む、問題がある項目の数（場所ごと）</summary>
    private readonly Dictionary<NameScope, int> _errorCounts = [];

    /// <summary>デザイン画面用</summary>
    public WindowNames() => InitializeComponent();

    internal WindowNames(ConversionPlan plan, List<PlanItem> conflicts, string suffix) : this()
    {
        _plan = plan;
        _rows = [.. conflicts.Select(x => new NameRow(x, OnRowChanged))];
        _rowsByScope = _rows.ToLookup(x => x.Item.Scope);
        suffixBox.Text = suffix;
        messageText.Text = $"変換後のファイル名が、すでにあるファイルか、ほかの変換後のファイルと重複しています（{conflicts.Count:#,0} 件）。" +
            "重複しない名前を入れてあります。必要なら直してください。";
        grid.ItemsSource = _rows;
        foreach (var scope in _rowsByScope)
            Validate(scope.Key);
        UpdateErrors();
    }

    internal IReadOnlyList<NameRow> Rows => _rows;
    internal bool CanConvert => okButton.IsEnabled;

    private void OnRowChanged(NameRow row)
    {
        if (row.IsIncluded)
            _excluded.Remove(row.Item);
        else
            _excluded.Add(row.Item);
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
        errorText.Text = count > 0 ? $"直す必要がある名前が {count:#,0} 件あります" : "";
        okButton.IsEnabled = count == 0;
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
        foreach (var unit in _plan.Units)
            unit.Items.RemoveAll(_excluded.Contains);
        Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
