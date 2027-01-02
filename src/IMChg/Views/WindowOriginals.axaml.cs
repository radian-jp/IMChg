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

    /// <param name="count">変換できた、変換前のファイルの数</param>
    /// <param name="renamed">拡張子だけを変えた画像の数</param>
    /// <param name="documents">変換できた PDF の数</param>
    /// <param name="updates">置き換える、すでにあるファイルの数</param>
    public WindowOriginals(string summary, int count, long size, int renamed, int documents, int updates, AppConfig config) : this()
    {
        _config = config;
        summaryText.Text = summary;
        questionText.Text = $"変換できた、変換前のファイル {count:#,0} 件（{SizeText.Format(size)}）をどうしますか？";
        keepNote.Text = $"作り直した ZIP は、名前に「{config.Suffix}」を付けて残します。7z、RAR、PDF は、拡張子だけが変わります。";
        deleteNote.Text = (config.UseRecycleBin ? "ごみ箱に移し、" : "完全に削除し（元には戻せません）、") + "変換後の ZIP を元の名前に置き換えます。";
        undoNote.Text = string.Join("", [
            count > 0 ? "変換後のファイルを削除して、変換前の状態に戻します。" : "",
            renamed > 0 ? "拡張子を変えた画像は、元の名前に戻します。" : ""]);
        if (count == 0)
        {
            // 拡張子を変えただけで、削除や移動をするものがない
            questionText.Text = $"拡張子を変えた画像 {renamed:#,0} 件をどうしますか？";
            keepText.Text = "このままにする";
            keepNote.IsVisible = deleteRadio.IsVisible = moveRadio.IsVisible = folderGrid.IsVisible = false;
        }
        updateNote.IsVisible = updates > 0;
        updateNote.Text = $"この画面を閉じると、「更新」を選んだ {updates:#,0} 件のファイルを、変換したものに置き換えます（古いファイルは、" +
            (config.UseRecycleBin ? "ごみ箱に移します" : "完全に削除します") + "）。「変換を取り消す」を選ぶと、置き換えません。";
        documentNote.IsVisible = documents > 0;
        documentNote.Text = $"PDF {documents:#,0} 件が含まれます。ZIP には、ページの画像だけが入っています。文字の検索やコピー、リンク、しおりは残らないため、必要なら PDF を残してください。";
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
            Close(deleteRadio.IsChecked == true ? OriginalAction.Delete : undoRadio.IsChecked == true ? OriginalAction.Undo : OriginalAction.Keep);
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
