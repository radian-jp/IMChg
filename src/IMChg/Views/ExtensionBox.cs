using Avalonia;
using Avalonia.Controls;
using IMChg.Conversion;
using System.ComponentModel;

namespace IMChg.Views;

/// <summary>
/// 変換ルールの拡張子を選ぶ欄。出力形式を変えると、選べる項目と選んでいる項目が同時に変わる。
/// バインディングでは、項目を入れ替えたときに選択が外れて戻らないため、順番を決めて更新する
/// </summary>
public sealed class ExtensionBox : ComboBox
{
    private ConversionRule? _rule;
    private bool _isUpdating;

    protected override Type StyleKeyOverride => typeof(ComboBox);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Attach();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Attach();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_rule != null)
            _rule.PropertyChanged -= OnRuleChanged;
        _rule = null;
    }

    private void Attach()
    {
        if (_rule != null)
            _rule.PropertyChanged -= OnRuleChanged;
        _rule = DataContext as ConversionRule;
        if (_rule != null)
            _rule.PropertyChanged += OnRuleChanged;
        UpdateItems();
    }

    private void OnRuleChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConversionRule.Extension))
            UpdateItems();
    }

    private void UpdateItems()
    {
        if (_rule == null || _isUpdating)
            return;
        _isUpdating = true;
        ItemsSource = _rule.ExtensionChoices;
        SelectedItem = _rule.Extension;
        _isUpdating = false;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SelectedItemProperty && !_isUpdating && _rule != null && SelectedItem is string extension)
            _rule.Extension = extension;
    }
}
