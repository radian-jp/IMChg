using IMChg.Imaging;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace IMChg.Conversion;

/// <summary>
/// 変換ルール。入力形式ごとに 1 件
/// </summary>
public sealed class ConversionRule : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public ImageFormat Input { get; set => Set(ref field, value); } = ImageFormat.Png;

    public ImageFormat Output
    {
        get;
        set
        {
            Set(ref field, value);
            Notify(nameof(HasExtensionChoices));
            Notify(nameof(Extension));
            Notify(nameof(CanLossless));
            Notify(nameof(IsLossless));
            Notify(nameof(UsesQuality));
        }
    } = ImageFormat.Jpeg;

    /// <summary>
    /// 変換後のファイルの拡張子（「.jpg」など）。出力形式に合わない値の場合は、その形式の最初の拡張子になる
    /// </summary>
    public string Extension
    {
        get => ExtensionChoices.Contains(field) ? field : ExtensionChoices[0];
        set => Set(ref field, value ?? "");
    } = "";

    /// <summary>出力形式で選べる拡張子</summary>
    [JsonIgnore]
    public string[] ExtensionChoices => Output.Extensions();

    [JsonIgnore]
    public bool HasExtensionChoices => ExtensionChoices.Length > 1;

    /// <summary>品質（1～100）。JPEG、非可逆の WebP、AVIF で使う</summary>
    public int Quality { get; set => Set(ref field, Math.Clamp(value, 1, 100)); } = 90;

    /// <summary>圧縮にかける手間（1=速い ～ 9=小さい）</summary>
    public int Effort { get; set => Set(ref field, Math.Clamp(value, 1, 9)); } = 6;

    /// <summary>可逆圧縮にする。WebP だけで使う</summary>
    public bool Lossless
    {
        get;
        set
        {
            Set(ref field, value);
            Notify(nameof(IsLossless));
            Notify(nameof(UsesQuality));
        }
    }

    [JsonIgnore]
    public bool CanLossless => Output == ImageFormat.WebP;

    [JsonIgnore]
    public bool IsLossless => CanLossless && Lossless;

    [JsonIgnore]
    public bool UsesQuality => Output is ImageFormat.Jpeg or ImageFormat.Avif || (CanLossless && !Lossless);

    public static bool IsValid(ConversionRule rule)
        => ImageFormats.Inputs.Contains(rule.Input) && ImageFormats.Outputs.Contains(rule.Output);

    private void Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        Notify(name);
    }

    private void Notify(string name) => PropertyChanged?.Invoke(this, new(name));
}
