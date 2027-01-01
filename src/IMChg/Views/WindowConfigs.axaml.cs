using Avalonia.Controls;
using Avalonia.Interactivity;
using IMChg.Config;

namespace IMChg.Views;

/// <summary>
/// 設定画面。「変更を適用」を選ぶと、設定を書き換えて true を返す
/// </summary>
public partial class WindowConfigs : Window
{
    private readonly AppConfig _config = new();

    /// <summary>デザイン画面用</summary>
    public WindowConfigs() => InitializeComponent();

    public WindowConfigs(AppConfig config) : this()
    {
        _config = config;
        threads.Maximum = AppConfig.MaxThreads;
        threadsNote.Text = string.Format(threadsNote.Text!, AppConfig.AutoThreads);
        ShowConfig(config);
    }

    private void ShowConfig(AppConfig config)
    {
        skipNotSmaller.IsChecked = config.SkipIfNotSmaller;
        skipTransparent.IsChecked = config.SkipTransparent;
        skipMultiFrame.IsChecked = config.SkipMultiFrame;
        storeZip.IsChecked = config.StoreZip;
        keepTimestamp.IsChecked = config.KeepTimestamp;
        suffix.Text = config.Suffix;
        threads.Value = config.Threads;
        useRecycleBin.IsChecked = config.UseRecycleBin;
    }

    private void OnResetClick(object? sender, RoutedEventArgs e) => ShowConfig(new AppConfig());

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        if (!AppConfig.IsValidSuffix(suffix.Text))
        {
            errorText.Text = "付加する名前が空か、ファイル名に使えない文字があります。";
            suffix.Focus();
            return;
        }

        _config.SkipIfNotSmaller = skipNotSmaller.IsChecked == true;
        _config.SkipTransparent = skipTransparent.IsChecked == true;
        _config.SkipMultiFrame = skipMultiFrame.IsChecked == true;
        _config.StoreZip = storeZip.IsChecked == true;
        _config.KeepTimestamp = keepTimestamp.IsChecked == true;
        _config.Suffix = suffix.Text!;
        _config.Threads = (int)(threads.Value ?? 0);
        _config.UseRecycleBin = useRecycleBin.IsChecked == true;
        Close(true);
    }
}
