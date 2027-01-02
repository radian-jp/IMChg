using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using IMChg.Config;
using IMChg.Conversion;
using IMChg.Imaging;
using IMChg.Views;
using System.Text.Json;

namespace IMChg.Tests;

[TestClass]
public class UiTests : TestBase
{
    /// <summary>環境変数 IMCHG_SCREENSHOTS にフォルダを指定すると、画面の画像を保存する</summary>
    private static async Task Capture(Window window, string name)
    {
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        if (Environment.GetEnvironmentVariable("IMCHG_SCREENSHOTS") is { Length: > 0 } folder)
            window.CaptureRenderedFrame()!.Save(Path.Combine(folder, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    private static void Click(Window window, string name) => window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [TestMethod]
    public Task メイン画面のルールとファイル() => RunOnUI(async () =>
    {
        var files = new[] { "画像10.png", "画像2.png", @"写真\x.png" }.Select(x => WriteFile(x, [1])).ToList();
        files.Add(Path.Combine(Folder, "写真"));
        files.Add(files[0].ToUpperInvariant());
        files.Add(WriteFile("x.txt", [1]));
        AppConfig? saved = null;
        var window = new MainWindow(new(), files, x => saved = x);
        window.Show();
        await Task.Delay(300);
        CollectionAssert.AreEqual(new[] { "x.png", "画像2.png", "画像10.png", "写真" }.Order().ToArray(), window.Files.Select(x => x.Name).Order().ToArray());
        Assert.IsLessThan(window.Files.ToList().FindIndex(x => x.Name == "画像10.png"), window.Files.ToList().FindIndex(x => x.Name == "画像2.png"));

        var rules = window.FindControl<DataGrid>("rulesGrid")!;
        rules.SelectAll();
        window.RemoveRules();
        Assert.AreEqual(1, rules.ItemsSource!.Cast<object>().Count());

        Click(window, "addRuleButton");
        Click(window, "addRuleButton");
        Assert.AreEqual(3, rules.ItemsSource!.Cast<object>().Count());
        rules.ItemsSource!.Cast<ConversionRule>().Last().Output = ImageFormat.WebP;
        // 出力形式を変えると、選べる拡張子も変わる
        var first = rules.ItemsSource!.Cast<ConversionRule>().First();
        Dispatcher.UIThread.RunJobs();
        var box = rules.GetVisualDescendants().OfType<ComboBox>().First(x => x.DataContext == first && x.SelectedItem is string);
        box.SelectedItem = ".jpeg";
        Assert.AreEqual(".jpeg", first.Extension);
        first.Output = ImageFormat.Tiff;
        Dispatcher.UIThread.RunJobs();
        Assert.AreEqual(".tif", box.SelectedItem);
        box.SelectedItem = ".tiff";
        Assert.AreEqual(".tiff", first.Extension);
        await Capture(window, "main");
        Click(window, "removeRuleButton");
        Assert.AreEqual(2, rules.ItemsSource!.Cast<object>().Count());

        var grid = window.FindControl<DataGrid>("filesGrid")!;
        grid.SelectedItems.Add(window.Files[0]);
        grid.SelectedItems.Add(window.Files[1]);
        Click(window, "removeFileButton");
        Assert.HasCount(2, window.Files);
        Click(window, "clearFilesButton");
        Assert.HasCount(0, window.Files);

        window.Close();
        Assert.HasCount(2, saved!.Rules);
    });

    [TestMethod]
    public Task 変換中に受け取ったものは_終わった後に登録する() => RunOnUI(async () =>
    {
        // 変換ルールに合う画像がないため、メッセージを表示したまま、変換中の状態で待つ
        var window = new MainWindow(new(), [WriteFile("a.webp", [1])], null);
        window.Show();
        await Task.Delay(300);
        Click(window, "startButton");
        for (var i = 0; window.OwnedWindows.Count == 0 && i < 100; i++)
            await Task.Delay(50);
        var status = window.FindControl<TextBlock>("statusText")!;

        await window.ReceiveAsync([WriteFile("b.png", [1]), WriteFile("c.png", [1])]);
        await window.ReceiveAsync([Folder]);
        Assert.HasCount(1, window.Files);
        StringAssert.Contains(status.Text, "3 件は、変換が終わった後に");

        window.OwnedWindows[0].Close();
        for (var i = 0; window.Files.Count == 1 && i < 100; i++)
            await Task.Delay(50);
        Assert.HasCount(4, window.Files);
        StringAssert.Contains(status.Text, "4 件を登録しています");

        await window.ReceiveAsync([WriteFile("d.png", [1])]);
        Assert.HasCount(5, window.Files);
        window.Close();
    });

    [TestMethod]
    public Task ファイル名の編集画面() => RunOnUI(async () =>
    {
        var png = Samples.Image(ImageFormat.Png);
        foreach (var name in new[] { "a.png", "b.png", "c.png" })
            WriteFile(name, png);
        WriteFile("a.jpg", [1]);
        WriteFile("b.jpg", [1]);
        var (plan, conflicts) = Plan(new(), Folder);
        var window = new WindowNames(plan, conflicts, "_conv");
        window.Show();
        Assert.IsTrue(window.CanConvert);

        window.Rows[0].OutputName = "b.jpg";
        Assert.IsFalse(window.CanConvert);
        window.Rows[0].OutputName = "c.jpg"; // 一覧にない、重複していなかったものとの重複
        Assert.IsFalse(window.CanConvert);
        window.Rows[1].OutputName = "x:.jpg";
        Assert.AreEqual("使えない文字があります", window.Rows[1].Error);
        await Capture(window, "names");
        window.Rows[1].OutputName = "x.png";
        Assert.IsFalse(window.CanConvert);
        window.Rows[1].OutputName = "x.jpg";
        window.Rows[0].Action = ConflictAction.Skip;
        Assert.IsTrue(window.CanConvert);
        Click(window, "okButton");
        Assert.AreEqual(2, plan.ItemCount);
    });

    [TestMethod]
    public Task 同じ画像とみられるものは_スキップを選んでおく() => RunOnUI(async () =>
    {
        for (var i = 0; i < 60; i++)
        {
            WriteFile($"{i:D2}.png", [1]);
            WriteFile($"{i:D2}.jpg", [2]);
        }
        var (plan, conflicts) = Plan(new(), Folder);
        foreach (var item in conflicts.Where((_, i) => i % 3 == 0))
            item.SameAs = item.DefaultOutputName;
        var window = new WindowNames(plan, conflicts, "_conv");
        window.Show();
        await Capture(window, "names_same");
        bool[] Included() => [.. window.Rows.Select(x => x.IsRename)];
        bool[] expected = [.. window.Rows.Select((_, i) => i % 3 != 0)];
        CollectionAssert.AreEqual(expected, Included());
        Assert.IsTrue(window.CanConvert);

        // 行を使い回しても、表示と値が合い、ほかの行の値が変わらない
        var grid = window.FindControl<DataGrid>("grid")!;
        void CheckShown()
        {
            Dispatcher.UIThread.RunJobs();
            var rows = grid.GetVisualDescendants().OfType<DataGridRow>().Where(x => x.IsVisible).ToList();
            Assert.IsNotEmpty(rows);
            foreach (var row in rows)
            {
                var data = (NameRow)row.DataContext!;
                var radios = row.GetVisualDescendants().OfType<RadioButton>().ToList();
                CollectionAssert.AreEqual(new bool?[] { data.IsRename, data.IsUpdate, data.IsSkip }, radios.Select(x => x.IsChecked).ToArray(), data.SourceName);
            }
        }
        foreach (var index in new[] { 59, 20, 40, 0, 31, 59, 0 })
        {
            grid.ScrollIntoView(window.Rows[index], null);
            CheckShown();
        }
        CollectionAssert.AreEqual(expected, Included());

        var first = grid.GetVisualDescendants().OfType<DataGridRow>().Single(x => x.DataContext == window.Rows[0]);
        var buttons = first.GetVisualDescendants().OfType<RadioButton>().ToList();
        foreach (var index in new[] { 0, 1, 2, 0 })
        {
            // 実際のクリックと同じ順に、選択してからイベントを発生させる
            var point = buttons[index].TranslatePoint(new(8, buttons[index].Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, Avalonia.Input.MouseButton.Left);
            window.MouseUp(point, Avalonia.Input.MouseButton.Left);
            CheckShown();
            Assert.AreEqual((ConflictAction)index, window.Rows[0].Action);
            Assert.AreEqual(index == 1 ? "00.jpg" : "00_conv.jpg", window.Rows[0].OutputName);
        }

        Click(window, "skipAllButton");
        CheckShown();
        Assert.IsTrue(window.Rows.All(x => x.IsSkip));
        Click(window, "updateAllButton");
        CheckShown();
        Assert.IsTrue(window.Rows.All(x => x.IsUpdate) && window.CanConvert);
        await Capture(window, "names_update");
        Click(window, "renameAllButton");
        CheckShown();
        Assert.IsTrue(window.Rows.All(x => x.IsRename && !x.Item.UpdatesExisting));
        window.Rows[5].Action = ConflictAction.Skip;
        Click(window, "okButton");
        Assert.AreEqual(59, plan.ItemCount);
    });

    [TestMethod]
    public Task 更新は_すでにあるファイルがある場合だけ選べる() => RunOnUI(() =>
    {
        foreach (var name in new[] { "a.png", "a.bmp", "a.jpg", "b.png", "b.bmp", "c.png" })
            WriteFile(name, [1]);
        Directory.CreateDirectory(Path.Combine(Folder, "c.jpg"));
        var (plan, conflicts) = Plan(new() { Rules = [new(), new() { Input = ImageFormat.Bmp }] }, Folder);
        var window = new WindowNames(plan, conflicts, "_conv");
        window.Show();
        NameRow Row(string name) => window.Rows.Single(x => x.SourceName == name);
        CollectionAssert.AreEquivalent(new[] { "a.png", "a.bmp" }, window.Rows.Where(x => x.CanUpdate).Select(x => x.SourceName).ToArray());

        // 同じファイルを更新するものは、1 つだけにする
        Click(window, "updateAllButton");
        Assert.AreEqual(1, window.Rows.Count(x => x.IsUpdate));
        Assert.IsTrue(window.CanConvert);
        Row("a.png").Action = Row("a.bmp").Action = ConflictAction.Update;
        Assert.IsFalse(window.CanConvert);
        Assert.AreNotEqual("", Row("a.png").Error);
        Row("a.png").Action = ConflictAction.Skip;
        Assert.IsTrue(window.CanConvert);
        window.Close();

        // 変換前のファイルは、ほかの変換の結果で置き換えない
        (plan, conflicts) = Plan(new() { Rules = [new(), new() { Input = ImageFormat.Jpeg }] }, Path.Combine(Folder, "a.png"), Path.Combine(Folder, "a.jpg"));
        window = new WindowNames(plan, conflicts, "_conv");
        Assert.IsFalse(window.Rows.Single(x => x.SourceName == "a.png").CanUpdate);
        return Task.CompletedTask;
    });

    [TestMethod]
    public Task 設定画面は_開いていないタブの設定も保存する() => RunOnUI(() =>
    {
        var config = new AppConfig
        {
            SkipIfNotSmaller = false, SkipArchiveIfNotSmaller = false, SkipTransparent = false, SkipMultiFrame = false, StoreZip = false, PdfDpi = 300,
            NormalizeExtensions = true, KeepTimestamp = false, Suffix = "_x", Threads = 3, UseRecycleBin = false
        };
        var before = JsonSerializer.Serialize(config, AppConfigJsonContext.ConfigTypeInfo);
        var window = new WindowConfigs(config);
        window.Show();
        Click(window, "applyButton");
        Assert.AreEqual(before, JsonSerializer.Serialize(config, AppConfigJsonContext.ConfigTypeInfo));
        return Task.CompletedTask;
    });

    [TestMethod]
    public Task そのほかの画面() => RunOnUI(async () =>
    {
        var config = new AppConfig();
        var configs = new WindowConfigs(config);
        configs.Show();
        var tabs = configs.FindControl<TabControl>("tabs")!;
        for (var i = 0; i < tabs.ItemCount; i++)
        {
            tabs.SelectedIndex = i;
            await Capture(configs, i == 0 ? "configs" : $"configs{i + 1}");
        }

        // 入力の間違いがある場合は、その欄があるタブを表示する
        var suffix = configs.FindControl<TextBox>("suffix")!;
        suffix.Text = "?";
        tabs.SelectedIndex = 0;
        Click(configs, "applyButton");
        Assert.AreEqual("出力", ((TabItem)tabs.SelectedItem!).Header);
        Assert.IsTrue(suffix.IsFocused);

        // 全削除は、確認画面で「キャンセル」が初めから選ばれていて、キャンセルすると何もしない
        foreach (var (button, closes) in new[] { ("Button2", false), ("Button1", true) })
        {
            Click(configs, "deleteAllButton");
            var message = configs.OwnedWindows.OfType<MessageBoxWindow>().Single();
            Assert.IsTrue(message.FindControl<Button>("Button2")!.IsDefault);
            await Capture(message, "delete_all");
            Click(message, button);
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(closes, !configs.IsVisible);
        }

        var about = new WindowAbout();
        about.Show();
        StringAssert.Contains(about.FindControl<TextBox>("textBox")!.Text, "rsimage");
        await Capture(about, "about");
        about.Close();

        var originals = new WindowOriginals("変換が終わりました（変換 120 件、350.0 MB → 42.0 MB）", 120, 350 << 20, 3, 2, 12, config);
        originals.Show();
        await Capture(originals, "originals");
        Assert.IsTrue(originals.FindControl<RadioButton>("keepRadio")!.IsChecked);
        originals.Close();

        var renamed = new WindowOriginals("変換が終わりました", 0, 0, 3, 0, 0, config);
        renamed.Show();
        await Capture(renamed, "originals_renamed");
        Assert.IsFalse(renamed.FindControl<RadioButton>("deleteRadio")!.IsVisible);
        Assert.IsTrue(renamed.FindControl<RadioButton>("undoRadio")!.IsVisible);
        renamed.Close();

        for (var i = 0; i < 12; i++)
            WriteFile($@"作品{i}\{i}.png", Samples.Image(ImageFormat.Png));
        var plan = Plan(config, Folder).Plan;
        var progress = new ConversionProgress(4, plan.ItemCount, plan.Units.Sum(x => x.Items.Sum(y => y.Size)));
        var window = new WindowProgress(plan, progress, () => { });
        window.Show();
        foreach (var unit in plan.Units.Take(5))
        {
            unit.State = UnitState.Done;
            unit.DoneCount = progress.DoneCount = progress.ConvertedCount = progress.DoneCount + 1;
            unit.DoneCount = 1;
            progress.DoneBytes = progress.ConvertedBytesIn += unit.Items[0].Size;
            progress.ConvertedBytesOut += unit.Items[0].Size / 5;
            await Task.Delay(550);
            window.Refresh();
        }
        plan.Units[5].State = UnitState.Running;
        progress.Current[0] = plan.Units[5].Items[0];
        window.Refresh();
        await Capture(window, "progress");
        window.Finish();
    });
}

[TestClass]
public class ConfigTests : TestBase
{
    [TestMethod]
    public void 設定を保存して読み込む()
    {
        var serializer = new JsonConfigSerializer<AppConfig>(AppConfigJsonContext.ConfigTypeInfo, Path.Combine(Folder, "a.json"));
        var initial = serializer.Load().Normalize();
        Assert.AreEqual((ImageFormat.Png, ImageFormat.Jpeg, 90), (initial.Rules.Single().Input, initial.Rules[0].Output, initial.Rules[0].Quality));

        serializer.Save(new() { Suffix = "_変換", Threads = 3, Rules = [new() { Input = ImageFormat.Bmp, Output = ImageFormat.WebP, Lossless = true }, new() { Output = ImageFormat.Tiff, Extension = ".tiff" }] });
        var loaded = serializer.Load().Normalize();
        Assert.AreEqual(".tiff", loaded.Rules[1].Extension);
        Assert.AreEqual(("_変換", 3, ImageFormat.Bmp, true), (loaded.Suffix, loaded.Threads, loaded.Rules[0].Input, loaded.Rules[0].IsLossless));
    }

    [TestMethod]
    public void 全削除では_IMChgが作ったものだけを削除する()
    {
        var config = new JsonConfigSerializer<AppConfig>(AppConfigJsonContext.ConfigTypeInfo, WriteFile(@"文書\RadianTools\IMChg\IMChg.config.json", [1]));
        WriteFile(@"文書\RadianTools\IMChg\IMChg.config.json.broken", [1]);
        WriteFile(@"文書\RadianTools\IMChg\Reports\IMChg_20270101_120000.html", [1]);
        WriteFile(@"文書\RadianTools\IMV\IMV.config.json", [1]);
        var logger = new Common.Logger { FilePath = WriteFile(@"記録\RadianTools\IMChg\IMChg.log", [1]) };
        WriteFile(@"記録\RadianTools\IMChg\IMChg.old.log", [1]);
        var reports = Path.Combine(Folder, @"文書\RadianTools\IMChg\Reports");

        // 空になったフォルダも削除し、ほかのアプリのものは残す
        Assert.IsEmpty(AppFiles.DeleteAll(config, reports, logger));
        CollectionAssert.AreEqual(new[] { @"文書\RadianTools\IMV\IMV.config.json" }, FileNames());
        Assert.IsFalse(Directory.Exists(Path.Combine(Folder, @"文書\RadianTools\IMChg")));
        Assert.IsFalse(Directory.Exists(Path.Combine(Folder, @"記録\RadianTools")));
        Assert.IsTrue(Directory.Exists(Path.Combine(Folder, "記録")));

        // 何もなくてもエラーにしない。利用者が置いたファイルは残す
        WriteFile(@"文書\RadianTools\IMChg\Reports\メモ.html", [1]);
        var locked = WriteFile(@"文書\RadianTools\IMChg\Reports\IMChg_20270101_120001.html", [1]);
        WriteFile(@"文書\RadianTools\IMChg\Reports\IMChg_20270101_120002.html", [1]);
        using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.HasCount(1, AppFiles.DeleteAll(config, reports, logger));
        Assert.HasCount(0, AppFiles.DeleteAll(config, reports, logger));
        CollectionAssert.AreEqual(new[] { "メモ.html" }, Directory.GetFiles(reports).Select(Path.GetFileName).ToArray());
    }

    [TestMethod]
    public void 使えない値を直す()
    {
        var config = new AppConfig { Rules = [], Suffix = "a/b", Threads = -5 }.Normalize();
        Assert.HasCount(1, config.Rules);
        Assert.AreEqual((AppConfig.DefaultSuffix, 0), (config.Suffix, config.Threads));
    }
}
