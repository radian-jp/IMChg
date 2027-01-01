using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using IMChg.Common;
using IMChg.Config;
using IMChg.Conversion;

namespace IMChg.Views;

/// <summary>
/// 変換前のファイルをどうするかを確認する画面。選ばずに閉じた場合は、<see cref="OriginalAction.Keep"/> を返す
/// </summary>
public partial class WindowOriginals : Window
{
    private readonly AppConfig _config = new();

    /// <summary>デザイン画面用</summary>
    public WindowOriginals() => InitializeComponent();

    public WindowOriginals(string summary, int count, long size, AppConfig config) : this()
    {
        _config = config;
        summaryText.Text = summary;
        questionText.Text = $"変換できた、変換前のファイル {count:#,0} 件（{SizeText.Format(size)}）をどうしますか？";
        keepNote.Text = $"作り直した ZIP は、名前に「{config.Suffix}」を付けて残します。7z と RAR は、拡張子だけが変わります。";
        deleteNote.Text = (config.UseRecycleBin ? "ごみ箱に移し、" : "完全に削除し（元には戻せません）、") + "変換後の ZIP を元の名前に置き換えます。";
        folderBox.Text = config.MoveFolder;
        // TextChanged は、最初の値を入れただけでも後から発生するため、利用者が欄を選んだときに切り替える
        folderBox.GotFocus += (_, _) => moveRadio.IsChecked = true;
    }

    private async void OnBrowseClick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = "移動先のフォルダ" });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
        {
            folderBox.Text = path;
            moveRadio.IsChecked = true;
        }
    }

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        if (moveRadio.IsChecked != true)
        {
            Close(deleteRadio.IsChecked == true ? OriginalAction.Delete : OriginalAction.Keep);
            return;
        }

        var folder = folderBox.Text?.Trim() ?? "";
        try
        {
            if (!Path.IsPathFullyQualified(folder))
                throw new IOException("移動先のフォルダを、ドライブ名から指定してください。");
            Directory.CreateDirectory(folder);
            _config.MoveFolder = folder;
            Close(OriginalAction.Move);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            errorText.Text = ex.Message;
            errorText.IsVisible = true;
        }
    }
}
