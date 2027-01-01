using Avalonia.Controls;
using Avalonia.Interactivity;
using IMChg.Config;

namespace IMChg.Views;

/// <summary>設定画面を閉じた後に行う処理</summary>
public enum WindowConfigsResult
{
    /// <summary>何もしない（×ボタンで閉じた場合を含む）</summary>
    Cancel,

    /// <summary>書き換えた設定を保存する</summary>
    Apply,

    /// <summary>IMChg が作ったファイルを削除して、終了する</summary>
    DeleteAll
}

/// <summary>
/// 設定画面。「変更を適用」を選ぶと、渡された設定を書き換える
/// </summary>
public partial class WindowConfigs : Window
{
    private readonly AppConfig _config = new();

    /// <summary>デザイン画面用</summary>
    public WindowConfigs() => InitializeComponent();

    public WindowConfigs(AppConfig config) : this()
    {
        _config = config;
        pdfDpi.ItemsSource = AppConfig.PdfDpiChoices;
        threads.Maximum = AppConfig.MaxThreads;
        threadsNote.Text = string.Format(threadsNote.Text!, AppConfig.AutoThreads);
        ShowConfig(config);
    }

    private void ShowConfig(AppConfig config)
    {
        skipNotSmaller.IsChecked = config.SkipIfNotSmaller;
        skipArchiveNotSmaller.IsChecked = config.SkipArchiveIfNotSmaller;
        skipTransparent.IsChecked = config.SkipTransparent;
        skipMultiFrame.IsChecked = config.SkipMultiFrame;
        pdfDpi.SelectedItem = config.PdfDpi;
        storeZip.IsChecked = config.StoreZip;
        normalizeExtensions.IsChecked = config.NormalizeExtensions;
        keepTimestamp.IsChecked = config.KeepTimestamp;
        suffix.Text = config.Suffix;
        threads.Value = config.Threads;
        useRecycleBin.IsChecked = config.UseRecycleBin;
    }

    private void OnResetClick(object? sender, RoutedEventArgs e) => ShowConfig(new AppConfig());

    private async void OnDeleteAllClick(object? sender, RoutedEventArgs e)
    {
        var result = await MessageBoxWindow.ShowOKCancel(
            this,
            "設定ファイル、変換結果（HTML）、エラーの記録をすべて削除して、IMChg を終了します。よろしいですか？\n\n" +
            "削除したファイルは元に戻せません。変換前と変換後の画像、圧縮ファイル、PDF は削除しません。",
            "全削除して終了",
            MessageBoxDefaultButton.Button2);
        if (result == DialogResult.OK)
            Close(WindowConfigsResult.DeleteAll);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(WindowConfigsResult.Cancel);

    private void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        if (!AppConfig.IsValidSuffix(suffix.Text))
        {
            errorText.Text = "付加する名前が空か、ファイル名に使えない文字があります。";
            tabs.SelectedItem = outputTab;
            UpdateLayout(); // 表示されるまで、入力欄を選べない
            suffix.Focus();
            return;
        }

        _config.SkipIfNotSmaller = skipNotSmaller.IsChecked == true;
        _config.SkipArchiveIfNotSmaller = skipArchiveNotSmaller.IsChecked == true;
        _config.SkipTransparent = skipTransparent.IsChecked == true;
        _config.SkipMultiFrame = skipMultiFrame.IsChecked == true;
        _config.PdfDpi = pdfDpi.SelectedItem is int dpi ? dpi : AppConfig.PdfDpiChoices[0];
        _config.StoreZip = storeZip.IsChecked == true;
        _config.NormalizeExtensions = normalizeExtensions.IsChecked == true;
        _config.KeepTimestamp = keepTimestamp.IsChecked == true;
        _config.Suffix = suffix.Text!;
        _config.Threads = (int)(threads.Value ?? 0);
        _config.UseRecycleBin = useRecycleBin.IsChecked == true;
        Close(WindowConfigsResult.Apply);
    }
}
