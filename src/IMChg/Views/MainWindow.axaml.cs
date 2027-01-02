using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using IMChg.Common;
using IMChg.Config;
using IMChg.Conversion;
using IMChg.Imaging;
using System.Collections.ObjectModel;
using System.Diagnostics;

namespace IMChg.Views;

public partial class MainWindow : Window
{
    private static readonly Geometry StartGeometry = Geometry.Parse("M5,3 L21,12 L5,21 Z");
    private static readonly Geometry StopGeometry = Geometry.Parse("M4,4 H20 V20 H4 Z");

    private readonly Action<AppConfig>? _save;
    private readonly ObservableCollection<ConversionRule> _rules = [];
    private AppConfig _config = new();
    private List<FileRow> _files = [];

    /// <summary>対象を調べているか、変換している間だけある</summary>
    private CancellationTokenSource? _cancellation;
    private bool _isBusy;

    /// <summary>変換している間に、後から起動した IMChg から受け取ったもの。終わった後に登録する</summary>
    private readonly List<string> _received = [];

    /// <summary>ファイルを全削除して終了するため、設定を保存しない</summary>
    private bool _discardsConfig;

    /// <summary>デザイン画面用</summary>
    public MainWindow() => InitializeComponent();

    public MainWindow(AppConfig config, IReadOnlyCollection<string> paths, Action<AppConfig>? save) : this()
    {
        _config = config;
        _save = save;
        foreach (var rule in config.Rules)
            _rules.Add(rule);
        rulesGrid.ItemsSource = _rules;
        subfoldersBox.IsChecked = config.IncludeSubfolders;
        zipBox.IsChecked = config.IncludeZip;
        config.MainWindowInfo.Restore(this);

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        Opened += (_, _) => _ = AddFilesAsync(paths);
        PositionChanged += (_, _) => _config.MainWindowInfo.Update(this);
        SizeChanged += (_, _) => _config.MainWindowInfo.Update(this);
        ShowFiles([]);
        UpdateButtons();
    }

    internal IReadOnlyList<FileRow> Files => _files;

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // 変換中は、中断して、書き込みが終わってから閉じてもらう
        if (_isBusy)
        {
            e.Cancel = true;
            statusText.Text = "変換中です。終了するには、先に停止してください。";
        }
        else
        {
            _config.MainWindowInfo.Update(this);
            SaveConfig();
        }
        base.OnClosing(e);
    }

    private void SaveConfig()
    {
        if (_discardsConfig)
            return;
        _config.Rules = [.. _rules];
        _config.IncludeSubfolders = subfoldersBox.IsChecked == true;
        _config.IncludeZip = zipBox.IsChecked == true;
        try
        {
            _save?.Invoke(_config);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Shared.Error(ex.ToString());
            statusText.Text = $"設定を保存できませんでした。{ex.Message}";
        }
    }

    private void UpdateButtons()
    {
        var idle = !_isBusy;
        rulesPanel.IsEnabled = filesGrid.IsEnabled = subfoldersBox.IsEnabled = zipBox.IsEnabled = configsButton.IsEnabled = idle;
        addRuleButton.IsEnabled = _rules.Count < ImageFormats.Inputs.Length;
        // 0 行にはできない
        removeRuleButton.IsEnabled = rulesGrid.SelectedItems.Count > 0 && _rules.Count > 1;
        removeFileButton.IsEnabled = idle && filesGrid.SelectedItems.Count > 0;
        clearFilesButton.IsEnabled = idle && _files.Count > 0;
        startButton.IsEnabled = _isBusy ? _cancellation is { IsCancellationRequested: false } : _files.Count > 0;
        startText.Text = _isBusy ? "停止" : "変換開始";
        startIcon.Data = _isBusy ? StopGeometry : StartGeometry;
        startButton.Classes.Set("start", idle);
        startButton.Classes.Set("stop", _isBusy);
    }

    #region 変換ルール

    private void OnAddRuleClick(object? sender, RoutedEventArgs e)
    {
        // まだルールがない形式を選ぶ
        var input = ImageFormats.Inputs.FirstOrDefault(x => _rules.All(y => y.Input != x));
        if (input == default)
            return;
        var rule = new ConversionRule { Input = input, Output = input == ImageFormat.Jpeg ? ImageFormat.WebP : ImageFormat.Jpeg };
        _rules.Add(rule);
        rulesGrid.SelectedItem = rule;
        rulesGrid.ScrollIntoView(rule, null);
        UpdateButtons();
    }

    private void OnRemoveRuleClick(object? sender, RoutedEventArgs e) => RemoveRules();

    private void OnRulesKeyDown(object? sender, KeyEventArgs e)
    {
        // 数値の入力欄で文字を消す場合は、行を削除しない
        if (e.Key != Key.Delete || e.Source is TextBox)
            return;
        e.Handled = true;
        RemoveRules();
    }

    internal void RemoveRules()
    {
        var selected = rulesGrid.SelectedItems.OfType<ConversionRule>().ToList();
        if (selected.Count >= _rules.Count)
        {
            statusText.Text = "変換ルールは 1 件以上必要なため、すべては削除できません。";
            return;
        }
        foreach (var rule in selected)
            _rules.Remove(rule);
        UpdateButtons();
    }

    private void OnRulesSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateButtons();

    #endregion

    #region ファイル一覧

    private void OnDragOver(object? sender, DragEventArgs e)
        => e.DragEffects = !_isBusy && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (!_isBusy && e.DataTransfer.TryGetFiles() is { } files)
            await AddFilesAsync([.. files.Select(x => x.TryGetLocalPath()).OfType<string>()]);
    }

    /// <summary>
    /// 後から起動した IMChg に渡されたものを登録し、ウィンドウを前に出す。
    /// </summary>
    internal Task ReceiveAsync(IReadOnlyCollection<string> paths)
    {
        NativeWindow.BringToFront(this);
        return AddFilesAsync(paths);
    }

    /// <summary>
    /// ファイルやフォルダを一覧に登録する。変換している間は、終わった後に登録する。
    /// </summary>
    /// <param name="paths">登録するファイルかフォルダ</param>
    /// <param name="prefix">登録した結果の前に表示する文</param>
    internal async Task AddFilesAsync(IReadOnlyCollection<string> paths, string prefix = "")
    {
        if (paths.Count == 0)
            return;
        var rows = _isBusy ? [] : await Task.Run(() => paths.Select(FileRow.Create).ToList());
        if (_isBusy)
        {
            _received.AddRange(paths);
            statusText.Text = $"受け取った {_received.Count} 件は、変換が終わった後に登録します。";
            return;
        }
        var before = _files.Count;
        ShowFiles(FileRow.Merge(_files, rows.OfType<FileRow>()));

        var unsupported = rows.Count(x => x == null);
        var duplicated = rows.Count - unsupported - (_files.Count - before);
        statusText.Text = prefix + string.Join("、", new[]
        {
            $"{_files.Count} 件を登録しています",
            duplicated > 0 ? $"重複した {duplicated} 件は登録していません" : "",
            unsupported > 0 ? $"対応していない {unsupported} 件は登録していません" : ""
        }.Where(x => x.Length > 0)) + "。";
    }

    private void ShowFiles(List<FileRow> files)
    {
        filesGrid.ItemsSource = _files = files;
        filesGrid.SelectedItems.Clear();
        emptyText.IsVisible = files.Count == 0;
        statusText.Text = files.Count == 0 ? "" : $"{files.Count} 件を登録しています。";
        UpdateButtons();
    }

    private void RemoveFiles()
    {
        var selected = filesGrid.SelectedItems.OfType<FileRow>().ToHashSet();
        if (selected.Count > 0)
            ShowFiles([.. _files.Where(x => !selected.Contains(x))]);
    }

    private void OnRemoveFileClick(object? sender, RoutedEventArgs e) => RemoveFiles();

    private void OnClearFilesClick(object? sender, RoutedEventArgs e) => ShowFiles([]);

    private void OnFilesKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete)
            return;
        e.Handled = true;
        RemoveFiles();
    }

    private void OnFilesSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateButtons();

    #endregion

    private async void OnConfigsClick(object? sender, RoutedEventArgs e)
    {
        switch (await new WindowConfigs(_config).ShowDialog<WindowConfigsResult>(this))
        {
            case WindowConfigsResult.Apply:
                SaveConfig();
                break;
            case WindowConfigsResult.DeleteAll:
                await DeleteAllAndCloseAsync();
                break;
        }
    }

    /// <summary>IMChg が作ったファイルを削除し、設定を保存せずに終了する</summary>
    private async Task DeleteAllAndCloseAsync()
    {
        _discardsConfig = true;
        IsEnabled = false;
        var errors = await Task.Run(() => AppFiles.DeleteAll(AppConfig.Shared, AppConfig.ReportFolder, Logger.Shared));
        if (errors.Count > 0)
            await MessageBoxWindow.ShowError(this, $"削除できないものがありました。\n\n{string.Join("\n", errors)}", "全削除して終了");
        Close();
    }

    private async void OnAboutClick(object? sender, RoutedEventArgs e) => await new WindowAbout().ShowDialog(this);

    #region 変換

    private async void OnStartClick(object? sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            _cancellation?.Cancel();
            UpdateButtons();
            return;
        }

        if (_rules.GroupBy(x => x.Input).FirstOrDefault(x => x.Count() > 1) is { } duplicated)
        {
            await MessageBoxWindow.ShowWarning(this,
                $"入力形式が {duplicated.Key.DisplayName()} のルールが複数あります。1 つの入力形式には、ルールを 1 つだけ登録してください。", "変換ルール");
            return;
        }

        SaveConfig();
        _isBusy = true;
        _cancellation = new();
        UpdateButtons();
        try
        {
            await ConvertAsync(_cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            statusText.Text = "停止しました。";
        }
        catch (Exception ex)
        {
            Logger.Shared.Error(ex.ToString());
            await MessageBoxWindow.ShowError(this, $"予期しないエラーが発生しました。\n\n{ex.Message}", "変換");
        }
        finally
        {
            _isBusy = false;
            _cancellation.Dispose();
            _cancellation = null;
            UpdateButtons();
        }

        if (_received.Count > 0)
        {
            string[] received = [.. _received];
            _received.Clear();
            await AddFilesAsync(received, $"{statusText.Text}変換中に受け取ったものを加え、");
        }
    }

    private async Task ConvertAsync(CancellationToken token)
    {
        statusText.Text = "対象のファイルを調べています…";
        string[] paths = [.. _files.Select(x => x.Path)];
        var plan = await Task.Run(() => PlanBuilder.Build(paths, _config, token), token);
        var conflicts = await Task.Run(() => NameResolver.Assign(plan, _config.Suffix), token);
        if (plan.ItemCount == 0 && plan.Errors.Count == 0)
        {
            statusText.Text = "変換ルールに合う画像がありません。";
            await MessageBoxWindow.ShowInformation(this, "変換ルールの入力形式に合う画像がありませんでした。", "変換");
            return;
        }

        if (conflicts.Count > 0)
        {
            const string Comparing = "ファイル名が重複した画像を、見比べています…";
            statusText.Text = Comparing;
            var progress = new Progress<int>(x =>
            {
                // 遅れて届いた場合に、次の表示を上書きしない
                if (statusText.Text?.StartsWith(Comparing) == true)
                    statusText.Text = $"{Comparing} {x:#,0} 件";
            });
            await Task.Run(() => DuplicateFinder.Find(conflicts, _config.ActualThreads, progress, token), token);

            statusText.Text = "変換後のファイル名が重複しています。";
            if (!await new WindowNames(plan, conflicts, _config.Suffix).ShowDialog<bool>(this))
                throw new OperationCanceledException();
            await Task.Run(() => NameResolver.PrepareUpdates(plan, _config.Suffix), token);
        }

        statusText.Text = "変換しています…";
        var engine = new ConversionEngine(plan, _config);
        var window = new WindowProgress(plan, engine.Progress, () =>
        {
            _cancellation?.Cancel();
            UpdateButtons();
        });
        ConversionResult result;
        window.Show(this);
        try
        {
            result = await Task.Run(() => engine.Run(token), CancellationToken.None);
        }
        finally
        {
            window.Finish();
        }
        plan.RestoreSkipped();

        await ShowResultAsync(result);
    }

    private async Task ShowResultAsync(ConversionResult result)
    {
        var reportPath = Path.Combine(AppConfig.ReportFolder, $"IMChg_{result.Started:yyyyMMdd_HHmmss}.html");
        await WriteReportAsync(result, reportPath, "");
        OpenFile(reportPath);

        var (before, after) = result.GetSizes();
        var summary = $"{(result.Canceled ? "中断しました" : "変換が終わりました")}（変換 {result.Count(ItemStatus.Converted):#,0} 件、" +
            (result.Count(ItemStatus.Renamed) is > 0 and var renamed ? $"拡張子の変更 {renamed:#,0} 件、" : "") +
            $"{SizeText.Format(before)} → {SizeText.Format(after)}）";
        statusText.Text = summary + "。";

        // 登録していたファイルの名前を変えた場合は、一覧も新しい名前にする
        var registered = _files;
        var names = OriginalFiles.GetRenamed(result).ToDictionary(x => x.SourcePath, x => x.OutputPath, StringComparer.OrdinalIgnoreCase);
        if (_files.Any(x => names.ContainsKey(x.Path)))
        {
            ShowFiles(FileRow.Merge([], _files.Select(x => names.TryGetValue(x.Path, out var path) ? FileRow.Create(path) : x).OfType<FileRow>()));
            statusText.Text = summary + "。";
        }

        var (count, size) = OriginalFiles.Count(result);
        if (count == 0 && names.Count == 0)
            return;

        var dialog = new WindowOriginals(summary, count, size, names.Count,
            result.Plan.Units.Count(x => x.IsDocument && x.Status == ItemStatus.Converted), OriginalFiles.GetUpdates(result).Count(), _config);
        var action = await dialog.ShowDialog<OriginalAction>(this);
        var (updateText, updateErrors) = action == OriginalAction.Undo ? ("", []) : await ApplyUpdatesAsync(result, names);
        if (action == OriginalAction.Keep)
        {
            await WriteReportAsync(result, reportPath, updateText + (count > 0 ? "変換前のファイルは、そのまま残しました。" : ""), updateErrors);
            if (updateText.Length > 0)
                statusText.Text = $"{summary}。{updateText}";
            await ShowErrorsAsync(updateErrors, "ファイルの更新");
            return;
        }

        SaveConfig();
        var isUndo = action == OriginalAction.Undo;
        var working = isUndo ? "変換を取り消しています…" : "変換前のファイルを処理しています…";
        var progress = new Progress<(int Done, int Total)>(x => statusText.Text = $"{working} {x.Done:#,0} / {x.Total:#,0}");
        statusText.Text = working;
        var processed = await Task.Run(() => isUndo
            ? OriginalFiles.Undo(result, progress)
            : OriginalFiles.Process(result, action, _config.MoveFolder, _config.UseRecycleBin, progress));
        processed.Errors.InsertRange(0, updateErrors);
        var text = updateText + (isUndo
            ? $"変換を取り消し、{processed.Done:#,0} 件を変換前の状態に戻しました。"
            : action == OriginalAction.Move
            ? $"変換前のファイル {processed.Done:#,0} 件を、{_config.MoveFolder} に移動しました。"
            : $"変換前のファイル {processed.Done:#,0} 件を、{(_config.UseRecycleBin ? "ごみ箱に移しました" : "削除しました")}。");
        await WriteReportAsync(result, reportPath, text, processed.Errors);

        // 遅れて届く進行状況で上書きされないよう、後から表示する
        Avalonia.Threading.Dispatcher.UIThread.Post(() => statusText.Text = text, Avalonia.Threading.DispatcherPriority.Background);

        if (isUndo)
            ShowFiles([.. registered.Select(x => !File.Exists(x.Path) && names.TryGetValue(x.Path, out var path) ? FileRow.Create(path) : x).OfType<FileRow>()]);

        // 登録していたファイルがなくなった場合は、一覧からも除く
        ShowFiles([.. _files.Where(x => Directory.Exists(x.Path) || File.Exists(x.Path))]);
        await ShowErrorsAsync(processed.Errors, isUndo ? "変換の取り消し" : "変換前のファイル");
    }

    /// <summary>「更新」を選んだファイルを置き換える</summary>
    /// <param name="names">拡張子を変えた、登録していたファイルの、前の名前と今の名前</param>
    private async Task<(string Text, List<(string Path, string Message)> Errors)> ApplyUpdatesAsync(ConversionResult result, Dictionary<string, string> names)
    {
        if (!OriginalFiles.GetUpdates(result).Any())
            return ("", []);
        const string Working = "すでにあるファイルを更新しています…";
        statusText.Text = Working;
        var updated = await Task.Run(() => OriginalFiles.ApplyUpdates(result, _config.UseRecycleBin));

        // 拡張子を変えて置き換えた場合は、もう一度名前が変わる
        var renamed = OriginalFiles.GetRenamed(result).Where(x => x.IsUpdated && names.ContainsKey(x.SourcePath))
            .ToDictionary(x => names[x.SourcePath], x => x.OutputPath, StringComparer.OrdinalIgnoreCase);
        if (_files.Any(x => renamed.ContainsKey(x.Path)))
            ShowFiles(FileRow.Merge([], _files.Select(x => renamed.TryGetValue(x.Path, out var path) ? FileRow.Create(path) : x).OfType<FileRow>()));
        return (updated.Done > 0 ? $"すでにあったファイル {updated.Done:#,0} 件を更新しました。" : "", updated.Errors);
    }

    private async Task ShowErrorsAsync(List<(string Path, string Message)> errors, string title)
    {
        if (errors.Count == 0)
            return;
        var text = string.Join("\n", errors.Take(10).Select(x => $"{x.Path}\n　{x.Message}"));
        await MessageBoxWindow.ShowWarning(this, $"{errors.Count:#,0} 件は処理できませんでした。すべての内容は、変換結果のファイルに書いてあります。\n\n{text}", title);
    }

    private async Task WriteReportAsync(ConversionResult result, string path, string originals, List<(string Path, string Message)>? errors = null)
    {
        try
        {
            await Task.Run(() => HtmlReport.Write(result, path, originals, errors ?? []));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Shared.Error(ex.ToString());
            await MessageBoxWindow.ShowError(this, $"変換結果のファイルを保存できませんでした。\n\n{ex.Message}", "変換結果");
        }
    }

    /// <summary>ファイルを、関連付けられたアプリ（HTML はブラウザ）で開く</summary>
    private static void OpenFile(string path)
    {
        try
        {
            if (File.Exists(path))
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            Logger.Shared.Error(ex.ToString());
        }
    }

    #endregion
}
