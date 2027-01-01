using IMChg.Conversion;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.Unicode;

namespace IMChg.Config;

public class AppConfig
{
    /// <summary>設定、変換結果、エラーの記録を置くフォルダを変える環境変数（動作確認などに使う）</summary>
    public const string FolderVariable = "IMCHG_DATA";

    public const int MaxThreads = 256;
    public const string DefaultSuffix = "_conv";

    /// <summary>PDF のページを描く解像度（dpi）の選択肢。先頭が初期値</summary>
    public static int[] PdfDpiChoices { get; } = [200, 300, 400];

    public static string Folder { get; } = Environment.GetEnvironmentVariable(FolderVariable) is { Length: > 0 } folder
        ? Path.GetFullPath(folder)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "RadianTools", "IMChg");

    public static JsonConfigSerializer<AppConfig> Shared { get; } = new(AppConfigJsonContext.ConfigTypeInfo, Path.Combine(Folder, "IMChg.config.json"));

    public static string ReportFolder => Path.Combine(Folder, "Reports");

    /// <summary>エラーの記録。環境変数で保存先を変えた場合は、動作確認で利用者の記録に触れないよう、そこに置く</summary>
    public static string LogPath => Path.Combine(
        Environment.GetEnvironmentVariable(FolderVariable) is { Length: > 0 }
            ? Folder
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RadianTools", "IMChg"),
        "IMChg.log");

    public WindowInfo MainWindowInfo { get; set; } = new();

    /// <summary>変換ルール。1 件以上</summary>
    public List<ConversionRule> Rules { get; set; } = [new()];

    /// <summary>サブフォルダを対象にする</summary>
    public bool IncludeSubfolders { get; set; } = true;

    /// <summary>圧縮ファイル（ZIP、7z、RAR）内を対象にする</summary>
    public bool IncludeZip { get; set; } = true;

    /// <summary>画像のファイルサイズが減らない場合は変換しない</summary>
    public bool SkipIfNotSmaller { get; set; } = true;

    /// <summary>圧縮ファイルを作り直しても、全体のサイズが減らない場合は、変換前のままにする</summary>
    public bool SkipArchiveIfNotSmaller { get; set; } = true;

    /// <summary>作り直した ZIP を無圧縮にする</summary>
    public bool StoreZip { get; set; } = true;

    /// <summary>PDF のページを描く解像度（dpi）</summary>
    public int PdfDpi { get; set; } = PdfDpiChoices[0];

    /// <summary>同時に変換する数。0 は自動</summary>
    public int Threads { get; set; } = 0;

    /// <summary>名前が重複したときに付ける名前</summary>
    public string Suffix { get; set; } = DefaultSuffix;

    /// <summary>透過のある画像は JPEG に変換しない</summary>
    public bool SkipTransparent { get; set; } = true;

    /// <summary>アニメーションと複数ページの画像は変換しない</summary>
    public bool SkipMultiFrame { get; set; } = true;

    /// <summary>出力形式と同じ形式の画像も、拡張子を変換ルールに揃える（名前だけを変える）</summary>
    public bool NormalizeExtensions { get; set; }

    /// <summary>変換後のファイルの日時を、元のファイルに合わせる</summary>
    public bool KeepTimestamp { get; set; } = true;

    /// <summary>「削除する」で、ごみ箱に移す</summary>
    public bool UseRecycleBin { get; set; } = true;

    /// <summary>「別フォルダに移動」で最後に選んだフォルダ</summary>
    public string MoveFolder { get; set; } = "";

    /// <summary>同時に変換する数の、自動の場合の値。ほかのアプリの動作を妨げないよう、論理プロセッサ数の半分にする</summary>
    [JsonIgnore]
    public static int AutoThreads => Math.Max(1, Environment.ProcessorCount / 2);

    [JsonIgnore]
    public int ActualThreads => Threads > 0 ? Math.Min(Threads, MaxThreads) : AutoThreads;

    /// <summary>設定ファイルを直接書き換えた場合などの、使えない値を直す</summary>
    public AppConfig Normalize()
    {
        Rules = [.. (Rules ?? []).Where(x => x != null && ConversionRule.IsValid(x))];
        if (Rules.Count == 0)
            Rules.Add(new());
        Threads = Math.Clamp(Threads, 0, MaxThreads);
        if (!IsValidSuffix(Suffix))
            Suffix = DefaultSuffix;
        if (!PdfDpiChoices.Contains(PdfDpi))
            PdfDpi = PdfDpiChoices[0];
        MainWindowInfo ??= new();
        MoveFolder ??= "";
        return this;
    }

    public static bool IsValidSuffix(string? suffix)
        => !string.IsNullOrWhiteSpace(suffix) && suffix.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && suffix.Length <= 50;
}

/// <summary>
/// 設定ファイルの読み書きに使う型情報（ソース生成）
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppConfig))]
internal partial class AppConfigJsonContext : JsonSerializerContext
{
    /// <summary>日本語をエスケープせずに書き込む設定にした型情報</summary>
    public static JsonTypeInfo<AppConfig> ConfigTypeInfo
        => new AppConfigJsonContext(new JsonSerializerOptions(Default.Options)
        {
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
        }).AppConfig;
}
