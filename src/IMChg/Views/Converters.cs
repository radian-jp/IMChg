using Avalonia.Data;
using Avalonia.Data.Converters;
using IMChg.Imaging;
using System.Globalization;

namespace IMChg.Views;

public sealed class FormatNameConverter : IValueConverter
{
    public static FormatNameConverter Shared { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is ImageFormat format ? format.DisplayName() : "";

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => BindingOperations.DoNothing;
}

/// <summary>数値の入力欄を設定につなぐための変換。欄が空の間は、設定に書き込まない</summary>
public sealed class NumberInputConverter : IValueConverter
{
    public static NumberInputConverter Shared { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => System.Convert.ToDecimal(value, culture);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is decimal number ? (int)number : BindingOperations.DoNothing;
}
