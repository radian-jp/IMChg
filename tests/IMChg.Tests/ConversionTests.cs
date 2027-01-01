using IMChg.Config;
using IMChg.Conversion;
using IMChg.Imaging;
using System.IO.Compression;

namespace IMChg.Tests;

[TestClass]
public class ConversionTests : TestBase
{
    private static bool IsJpeg(byte[] data) => ImageInspector.Inspect(data).Format == ImageFormat.Jpeg;

    private static AppConfig ConfigFor(ImageFormat input, ImageFormat output) => new() { Rules = [new() { Input = input, Output = output }] };

    [TestMethod]
    public void フォルダの画像を変換し_元のファイルは残す()
    {
        var time = new DateTime(2021, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(WriteFile("a.png", Samples.Image(ImageFormat.Png)), time);
        WriteFile(@"sub\b.PNG", Samples.Image(ImageFormat.Png));
        WriteFile("c.txt", [1]);

        var result = Convert(new(), Folder);

        CollectionAssert.AreEqual(new[] { "a.jpg", "a.png", "c.txt", @"sub\b.PNG", @"sub\b.jpg" }, FileNames());
        Assert.IsTrue(IsJpeg(File.ReadAllBytes(Path.Combine(Folder, "a.jpg"))));
        Assert.AreEqual(time, File.GetLastWriteTimeUtc(Path.Combine(Folder, "a.jpg")));
        Assert.AreEqual(2, result.Count(ItemStatus.Converted));
        Assert.IsFalse(result.Canceled);
    }

    [TestMethod]
    public void サブフォルダとZIPを対象にしない設定()
    {
        WriteFile(@"sub\b.png", Samples.Image(ImageFormat.Png));
        WriteZip("z.zip", CompressionLevel.NoCompression, ("a.png", Samples.Image(ImageFormat.Png)));
        Assert.AreEqual(0, Plan(new() { IncludeSubfolders = false, IncludeZip = false }, Folder).Plan.ItemCount);
        Assert.AreEqual(2, Plan(new(), Folder).Plan.ItemCount);
    }

    [TestMethod]
    public void 重なる登録でも_一度だけ変換する()
    {
        var file = WriteFile(@"sub\b.png", Samples.Image(ImageFormat.Png));
        Assert.AreEqual(1, Plan(new(), Folder, Path.Combine(Folder, "sub"), file).Plan.ItemCount);
    }

    [TestMethod]
    public void 透過のある画像は_設定に従う()
    {
        WriteFile("clear.png", Samples.Image(ImageFormat.Png, transparent: true));
        var result = Convert(new(), Folder);
        Assert.AreEqual(ItemStatus.Skipped, Item(result, "clear.png").Status);
        CollectionAssert.AreEqual(new[] { "clear.png" }, FileNames());

        Assert.AreEqual(1, Convert(new() { SkipTransparent = false }, Folder).Count(ItemStatus.Converted));
    }

    [TestMethod]
    public void 透過を残せる形式には_透過があっても変換する()
    {
        WriteFile("clear.png", Samples.Image(ImageFormat.Png, transparent: true));
        Assert.AreEqual(1, Convert(ConfigFor(ImageFormat.Png, ImageFormat.WebP), Folder).Count(ItemStatus.Converted));
    }

    [TestMethod]
    public void アルファがあっても_すべて不透明なら変換する()
    {
        // 可逆の WebP は、透過の有無をヘッダーから判断できない
        WriteFile("a.webp", Samples.Image(ImageFormat.WebP, lossless: true));
        Assert.AreEqual(1, Convert(ConfigFor(ImageFormat.WebP, ImageFormat.Jpeg), Folder).Count(ItemStatus.Converted));
    }

    [TestMethod]
    public void サイズが減らない画像は_設定に従う()
    {
        WriteFile("flat.png", Samples.Image(ImageFormat.Png, noise: false, width: 16, height: 16));
        Assert.AreEqual(ItemStatus.NotSmaller, Item(Convert(new(), Folder), "flat.png").Status);
        CollectionAssert.AreEqual(new[] { "flat.png" }, FileNames());
        Assert.AreEqual(1, Convert(new() { SkipIfNotSmaller = false, SkipArchiveIfNotSmaller = false }, Folder).Count(ItemStatus.Converted));
    }

    [TestMethod]
    public void 複数フレームと複数ページは変換しない()
    {
        WriteFile("one.gif", Samples.Gif(1));
        WriteFile("two.gif", Samples.Gif(2));
        WriteFile("one.tif", Samples.Tiff(1));
        WriteFile("two.tif", Samples.Tiff(2));
        var config = new AppConfig
        {
            SkipIfNotSmaller = false, SkipArchiveIfNotSmaller = false,
            Rules = [new() { Input = ImageFormat.Gif, Output = ImageFormat.Png }, new() { Input = ImageFormat.Tiff, Output = ImageFormat.WebP }]
        };
        var result = Convert(config, Folder);
        Assert.AreEqual(ItemStatus.Converted, Item(result, "one.gif").Status, Item(result, "one.gif").Message);
        Assert.AreEqual(ItemStatus.Skipped, Item(result, "two.gif").Status);
        Assert.AreEqual(ItemStatus.Converted, Item(result, "one.tif").Status, Item(result, "one.tif").Message);
        Assert.AreEqual(ItemStatus.Skipped, Item(result, "two.tif").Status);
    }

    [TestMethod]
    public void 壊れた画像と_中身が違う画像()
    {
        WriteFile("broken.png", [1, 2, 3, 4]);
        WriteFile("empty.png", []);
        WriteFile("jpeg.png", Samples.Image(ImageFormat.Jpeg));
        var result = Convert(new(), Folder);
        Assert.AreEqual(ItemStatus.Failed, Item(result, "broken.png").Status);
        Assert.AreEqual(ItemStatus.Failed, Item(result, "empty.png").Status);
        Assert.AreEqual(ItemStatus.Skipped, Item(result, "jpeg.png").Status);
        Assert.AreEqual(3, FileNames().Length);
    }

    [TestMethod]
    [DataRow(ImageFormat.Jpeg)]
    [DataRow(ImageFormat.Png)]
    [DataRow(ImageFormat.WebP)]
    [DataRow(ImageFormat.Avif)]
    [DataRow(ImageFormat.Tiff)]
    [DataRow(ImageFormat.Bmp)]
    public void すべての出力形式に変換できる(ImageFormat output)
    {
        var input = output == ImageFormat.Png ? ImageFormat.Bmp : ImageFormat.Png;
        WriteFile("a" + input.Extensions()[0], Samples.Image(input));
        var config = ConfigFor(input, output);
        config.SkipIfNotSmaller = false;
        var result = Convert(config, Folder);
        Assert.AreEqual(1, result.Count(ItemStatus.Converted));
        Assert.AreEqual(output, ImageInspector.Inspect(File.ReadAllBytes(Path.Combine(Folder, "a" + output.Extensions()[0]))).Format);
    }

    [TestMethod]
    public void 名前が重複するものだけに_付加する名前を付ける()
    {
        var png = Samples.Image(ImageFormat.Png);
        WriteFile("a.png", png);
        WriteFile("a.jpg", [9]);
        WriteFile("b.png", png);
        WriteFile("b.bmp", Samples.Image(ImageFormat.Bmp));
        WriteFile("c.png", png);
        var config = new AppConfig { Rules = [new(), new() { Input = ImageFormat.Bmp }] };
        var (plan, conflicts) = Plan(config, Folder);

        CollectionAssert.AreEquivalent(new[] { "a.png", "b.png", "b.bmp" }, conflicts.Select(x => x.SourceName).ToArray());
        new ConversionEngine(plan, config).Run(CancellationToken.None);
        CollectionAssert.AreEqual(new[] { "a.jpg", "a.png", "a_conv.jpg", "b.bmp", "b.jpg", "b.png", "b_conv.jpg", "c.jpg", "c.png" }, FileNames());
        CollectionAssert.AreEqual(new byte[] { 9 }, File.ReadAllBytes(Path.Combine(Folder, "a.jpg")));
    }

    [TestMethod]
    public void 調べた後にできたファイルは上書きしない()
    {
        WriteFile("a.png", Samples.Image(ImageFormat.Png));
        var config = new AppConfig();
        var (plan, _) = Plan(config, Folder);
        WriteFile("a.jpg", [9]);
        Assert.AreEqual(1, new ConversionEngine(plan, config).Run(CancellationToken.None).Count(ItemStatus.Failed));
        CollectionAssert.AreEqual(new byte[] { 9 }, File.ReadAllBytes(Path.Combine(Folder, "a.jpg")));
        CollectionAssert.AreEqual(new[] { "a.jpg", "a.png" }, FileNames());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ZIPを別の名前で作り直し_削除すると置き換える(bool store)
    {
        var (png, text) = (Samples.Image(ImageFormat.Png), new byte[50000]);
        var path = WriteZip("本.zip", CompressionLevel.Optimal,
            ("表紙.png", png), ("中/", []), ("中/表.jpg", [1, 2]), ("中/表.png", png), ("中/メモ.txt", text), ("broken.png", [1, 2, 3]));
        var original = File.ReadAllBytes(path);

        // 無圧縮では、0 が続くファイルの分だけ大きくなるため、サイズによらず作る
        var config = new AppConfig { StoreZip = store, SkipIfNotSmaller = false, SkipArchiveIfNotSmaller = false };
        var result = Convert(config, path);

        CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
        var output = Path.Combine(Folder, "本_conv.zip");
        using (var archive = ZipFile.OpenRead(output))
        {
            CollectionAssert.AreEqual(new[] { "表紙.jpg", "中/", "中/表.jpg", "中/表_conv.jpg", "中/メモ.txt", "broken.png" }, archive.Entries.Select(x => x.FullName).ToArray());
            Assert.AreEqual(new DateTime(2020, 1, 2, 3, 4, 6), archive.Entries[0].LastWriteTime.DateTime);
            var memo = archive.GetEntry("中/メモ.txt")!;
            Assert.AreEqual(store, memo.CompressedLength == memo.Length);
            using var stream = new MemoryStream();
            using (var entry = archive.Entries[0].Open())
                entry.CopyTo(stream);
            Assert.IsTrue(IsJpeg(stream.ToArray()));
        }
        Assert.AreEqual(ItemStatus.Failed, Item(result, "broken.png").Status);

        var converted = File.ReadAllBytes(output);
        var processed = OriginalFiles.Process(result, OriginalAction.Delete, "", useRecycleBin: false);
        Assert.AreEqual(1, processed.Done);
        Assert.IsEmpty(processed.Errors);
        CollectionAssert.AreEqual(new[] { "本.zip" }, FileNames());
        CollectionAssert.AreEqual(converted, File.ReadAllBytes(path));
    }

    [TestMethod]
    public void 変換できるものがないZIPや_小さくならないZIPは作らない()
    {
        WriteZip("a.zip", CompressionLevel.NoCompression, ("a.png", Samples.Image(ImageFormat.Png, transparent: true)));
        // 画像は小さくなるが、圧縮されていたほかのファイルを無圧縮にするため、全体は大きくなる
        WriteZip("b.zip", CompressionLevel.Optimal, ("b.png", Samples.Image(ImageFormat.Png)), ("zero.dat", new byte[500000]));
        var result = Convert(new(), Folder);
        CollectionAssert.AreEqual(new[] { "a.zip", "b.zip" }, FileNames());
        Assert.AreEqual(ItemStatus.NotSmaller, Item(result, "b.png").Status);
        Assert.AreEqual(0, OriginalFiles.Count(result).Count);

        // 画像ごとの設定と、圧縮ファイル全体の設定は、別々に働く
        Convert(new() { SkipIfNotSmaller = false }, Folder);
        CollectionAssert.AreEqual(new[] { "a.zip", "b.zip" }, FileNames());
        Assert.AreEqual(ItemStatus.Converted, Item(Convert(new() { SkipArchiveIfNotSmaller = false }, Folder), "b.png").Status);
        CollectionAssert.AreEqual(new[] { "a.zip", "b.zip", "b_conv.zip" }, FileNames());
    }

    [TestMethod]
    public void 中身が壊れたZIPは作り直さない()
    {
        var png = Samples.Image(ImageFormat.Png);
        var path = WriteZip("a.zip", CompressionLevel.NoCompression, ("a.png", png), ("b.dat", [.. Enumerable.Repeat((byte)7, 1000)]));
        var data = File.ReadAllBytes(path);
        data[data.AsSpan().IndexOf(Enumerable.Repeat((byte)7, 100).ToArray()) + 50] = 8;
        File.WriteAllBytes(path, data);
        File.WriteAllBytes(Path.Combine(Folder, "c.zip"), [1, 2, 3]);

        var result = Convert(new(), Folder);
        Assert.AreEqual(ItemStatus.Failed, result.Plan.Units.Single().Status);
        Assert.AreEqual(1, result.Plan.Errors.Count);
        CollectionAssert.AreEqual(new[] { "a.zip", "c.zip" }, FileNames());
    }

    [TestMethod]
    public void ルールで選んだ拡張子を付ける()
    {
        WriteFile("a.png", Samples.Image(ImageFormat.Png));
        WriteFile("b.bmp", Samples.Image(ImageFormat.Bmp));
        WriteFile("c.jpg", Samples.Image(ImageFormat.Jpeg));
        WriteZip("z.zip", CompressionLevel.NoCompression, ("d.png", Samples.Image(ImageFormat.Png)));
        var config = new AppConfig
        {
            SkipIfNotSmaller = false, SkipArchiveIfNotSmaller = false,
            Rules =
            [
                new() { Extension = ".jpeg" },
                new() { Input = ImageFormat.Bmp, Output = ImageFormat.Tiff, Extension = ".tiff" },
                new() { Input = ImageFormat.Jpeg, Output = ImageFormat.Jpeg, Extension = ".jpeg" }
            ]
        };
        var result = Convert(config, Folder);
        CollectionAssert.AreEqual(new[] { "a.jpeg", "a.png", "b.bmp", "b.tiff", "c.jpeg", "c.jpg", "z.zip", "z_conv.zip" }, FileNames());
        using (var archive = ZipFile.OpenRead(Path.Combine(Folder, "z_conv.zip")))
            Assert.AreEqual("d.jpeg", archive.Entries.Single().FullName);

        OriginalFiles.Process(result, OriginalAction.Delete, "", false);
        CollectionAssert.AreEqual(new[] { "a.jpeg", "b.tiff", "c.jpeg", "z.zip" }, FileNames());
    }

    [TestMethod]
    public void 出力形式に合わない拡張子は_その形式の最初のものにする()
    {
        var rule = new ConversionRule();
        Assert.AreEqual(".jpg", rule.Extension);
        rule.Extension = ".jpeg";
        rule.Output = ImageFormat.Tiff;
        Assert.AreEqual(".tif", rule.Extension);
        Assert.IsTrue(rule.HasExtensionChoices);
        rule.Output = ImageFormat.WebP;
        Assert.AreEqual(".webp", rule.Extension);
        Assert.IsFalse(rule.HasExtensionChoices);
    }

    [TestMethod]
    public void 同じ形式の画像の拡張子を_ルールに揃える()
    {
        var jpeg = Samples.Image(ImageFormat.Jpeg);
        var png = Samples.Image(ImageFormat.Png);
        WriteFile("a.png", png);
        WriteFile("b.jpeg", jpeg);
        WriteFile("c.JPG", jpeg);
        WriteFile("d.tiff", [1]); // TIFF に出力するルールはない
        WriteFile("e.jpeg", jpeg);
        WriteFile("e.jpg", [1]);
        WriteZip("x.zip", CompressionLevel.NoCompression, ("p.png", png), (@"s/q.jpeg", jpeg));
        WriteZip("y.zip", CompressionLevel.NoCompression, ("q.jpeg", jpeg)); // 変換する画像がない
        var config = new AppConfig { SkipIfNotSmaller = false, SkipArchiveIfNotSmaller = false };
        Assert.AreEqual(2, Plan(config, Folder).Plan.ItemCount); // 初期設定では対象にしない

        config.NormalizeExtensions = true;
        var (plan, conflicts) = Plan(config, Folder);
        Assert.AreEqual("e.jpeg", conflicts.Single().SourceName);
        var result = new ConversionEngine(plan, config).Run(CancellationToken.None);
        CollectionAssert.AreEqual(new[] { "a.jpg", "a.png", "b.jpg", "c.JPG", "d.tiff", "e.jpg", "e_conv.jpg", "x.zip", "x_conv.zip", "y.zip" }, FileNames());
        CollectionAssert.AreEqual(jpeg, File.ReadAllBytes(Path.Combine(Folder, "b.jpg")));
        CollectionAssert.AreEqual(new byte[] { 1 }, File.ReadAllBytes(Path.Combine(Folder, "e.jpg")));
        Assert.AreEqual((2, 3), (result.Count(ItemStatus.Converted), result.Count(ItemStatus.Renamed)));
        using (var archive = ZipFile.OpenRead(Path.Combine(Folder, "x_conv.zip")))
        {
            CollectionAssert.AreEqual(new[] { "p.jpg", "s/q.jpg" }, archive.Entries.Select(x => x.FullName).ToArray());
            Assert.AreEqual(jpeg.Length, archive.Entries[1].Length);
        }

        // 名前を変えただけのものは、削除の対象にしない
        Assert.AreEqual(2, OriginalFiles.Count(result).Count);
        using var writer = new StringWriter();
        HtmlReport.Write(result, writer, "", []);
        StringAssert.Contains(writer.ToString(), "拡張子を変更");
    }

    [TestMethod]
    public void 圧縮し直しても小さくならない画像は_拡張子だけを揃える()
    {
        var jpeg = Samples.Image(ImageFormat.Jpeg);
        WriteFile("a.jpeg", jpeg);
        WriteZip("x.zip", CompressionLevel.NoCompression, ("a.jpeg", jpeg), ("b.png", Samples.Image(ImageFormat.Png, 400, 300)));
        var config = new AppConfig { NormalizeExtensions = true, Rules = [new(), new() { Input = ImageFormat.Jpeg, Quality = 100 }] };
        var result = Convert(config, Folder);
        CollectionAssert.AreEqual(new[] { "a.jpg", "x.zip", "x_conv.zip" }, FileNames());
        CollectionAssert.AreEqual(jpeg, File.ReadAllBytes(Path.Combine(Folder, "a.jpg")));
        Assert.AreEqual(2, result.Count(ItemStatus.Renamed));
        using var archive = ZipFile.OpenRead(Path.Combine(Folder, "x_conv.zip"));
        CollectionAssert.AreEqual(new[] { "a.jpg", "b.jpg" }, archive.Entries.Select(x => x.FullName).ToArray());
        Assert.AreEqual(jpeg.Length, archive.Entries[0].Length);
    }

    [TestMethod]
    public void 変換を取り消すと_すべて変換前の状態に戻る()
    {
        var (png, jpeg) = (Samples.Image(ImageFormat.Png), Samples.Image(ImageFormat.Jpeg));
        WriteFile("a.png", png);
        WriteFile("b.jpeg", jpeg);
        WriteFile("c.bmp", Samples.Image(ImageFormat.Bmp));
        WriteFile("c.jpg", jpeg); // 名前が重複する、すでにあるファイル
        WriteFile("s/d.webp", Samples.Image(ImageFormat.WebP)); // 同じ形式での圧縮し直し
        WriteZip("x.zip", CompressionLevel.NoCompression, ("p.png", png), ("q.jpeg", jpeg));
        string[] Snapshot() => [.. Directory.GetFiles(Folder, "*", SearchOption.AllDirectories).Order()
            .Select(x => $"{x} {File.GetLastWriteTimeUtc(x):O} {System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(x)))}")];

        var before = Snapshot();
        var result = Convert(new AppConfig
        {
            SkipIfNotSmaller = false, SkipArchiveIfNotSmaller = false, NormalizeExtensions = true,
            Rules = [new(), new() { Input = ImageFormat.Bmp }, new() { Input = ImageFormat.WebP, Output = ImageFormat.WebP }]
        }, Folder);
        Assert.AreEqual((4, 2), (result.Count(ItemStatus.Converted), result.Count(ItemStatus.Renamed)));
        Assert.AreEqual(before.Length + 4, Snapshot().Length);

        var undone = OriginalFiles.Undo(result);
        Assert.AreEqual(0, undone.Errors.Count);
        Assert.AreEqual(5, undone.Done);
        CollectionAssert.AreEqual(before, Snapshot());
    }

    [TestMethod]
    public void 取り消すときに_失われる画像があれば残す()
    {
        var png = Samples.Image(ImageFormat.Png);
        foreach (var name in new[] { "a.png", "b.png", "c.png" })
            WriteFile(name, png);
        WriteFile("d.jpeg", Samples.Image(ImageFormat.Jpeg));
        var result = Convert(new AppConfig { SkipIfNotSmaller = false, NormalizeExtensions = true }, Folder);
        File.Delete(Path.Combine(Folder, "a.png")); // 変換前のファイルがない
        WriteFile("b.jpg", [1]); // 変換後のファイルが変わった
        WriteFile("d.jpeg", [2]); // 元の名前が使われている

        var undone = OriginalFiles.Undo(result);
        CollectionAssert.AreEqual(new[] { "a.jpg", "b.jpg", "b.png", "c.png", "d.jpeg", "d.jpg" }, FileNames());
        CollectionAssert.AreEqual(new byte[] { 2 }, File.ReadAllBytes(Path.Combine(Folder, "d.jpeg")));
        Assert.AreEqual((1, 3), (undone.Done, undone.Errors.Count));
    }

    [TestMethod]
    public void 同じ形式の圧縮し直しは_削除すると元の名前になる()
    {
        var path = WriteFile("a.jpeg", Samples.Image(ImageFormat.Jpeg));
        var config = new AppConfig { Rules = [new() { Input = ImageFormat.Jpeg, Output = ImageFormat.Jpeg, Extension = ".jpeg", Quality = 20 }] };
        var (plan, conflicts) = Plan(config, Folder);
        Assert.IsEmpty(conflicts);
        var result = new ConversionEngine(plan, config).Run(CancellationToken.None);
        CollectionAssert.AreEqual(new[] { "a.jpeg", "a_conv.jpeg" }, FileNames());
        var size = new FileInfo(Path.Combine(Folder, "a_conv.jpeg")).Length;
        OriginalFiles.Process(result, OriginalAction.Delete, "", useRecycleBin: false);
        CollectionAssert.AreEqual(new[] { "a.jpeg" }, FileNames());
        Assert.AreEqual(size, new FileInfo(path).Length);
    }

    [TestMethod]
    public void 別フォルダに移動すると_構成を保つ()
    {
        var png = Samples.Image(ImageFormat.Png);
        WriteFile(@"in\a.png", png);
        WriteFile(@"in\sub\b.png", png);
        WriteZip(@"in\z.zip", CompressionLevel.NoCompression, ("c.png", png));
        WriteFile(@"out\in\a.png", [5]);
        var result = Convert(new(), Path.Combine(Folder, "in"));
        var processed = OriginalFiles.Process(result, OriginalAction.Move, Path.Combine(Folder, "out"), false);
        Assert.AreEqual(3, processed.Done);
        CollectionAssert.AreEqual(new[] { @"in\a.jpg", @"in\sub\b.jpg", @"in\z.zip", @"out\in\a (2).png", @"out\in\a.png", @"out\in\sub\b.png", @"out\in\z.zip" }, FileNames());
    }

    [TestMethod]
    public void 変換した後に変わったファイルは削除しない()
    {
        var path = WriteFile("a.png", Samples.Image(ImageFormat.Png));
        WriteFile("b.png", Samples.Image(ImageFormat.Png));
        var result = Convert(new(), Folder);
        File.WriteAllBytes(path, [1]);
        File.Delete(Path.Combine(Folder, "b.jpg"));
        var processed = OriginalFiles.Process(result, OriginalAction.Delete, "", false);
        Assert.AreEqual(0, processed.Done);
        Assert.HasCount(2, processed.Errors);
        CollectionAssert.AreEqual(new[] { "a.jpg", "a.png", "b.png" }, FileNames());
    }

    [TestMethod]
    public void 中断すると_不完全なファイルを残さない()
    {
        var png = Samples.Image(ImageFormat.Png, 600, 400);
        for (var i = 0; i < 200; i++)
            WriteFile($"{i}.png", png);
        WriteZip("z.zip", CompressionLevel.NoCompression, [.. Enumerable.Range(0, 200).Select(x => ($"{x}.png", png))]);

        var config = new AppConfig { Threads = 2 };
        var engine = new ConversionEngine(Plan(config, Folder).Plan, config);
        using var cancellation = new CancellationTokenSource();
        var run = Task.Run(() => engine.Run(cancellation.Token));
        Assert.IsTrue(SpinWait.SpinUntil(() => engine.Progress.DoneCount >= 10, 20000));
        cancellation.Cancel();
        Assert.IsTrue(run.Wait(10000));

        var result = run.Result;
        Assert.IsTrue(result.Canceled);
        var names = FileNames();
        Assert.IsFalse(names.Any(x => x.Contains("imchg-tmp") || x == "z_conv.zip"));
        Assert.AreEqual(names.Count(x => x.EndsWith(".jpg")), result.Count(ItemStatus.Converted));

        // 変換できたものだけを削除する
        OriginalFiles.Process(result, OriginalAction.Delete, "", false);
        Assert.AreEqual(200, FileNames().Count(x => !x.EndsWith(".zip")));
    }

    [TestMethod]
    public void 結果のHTML()
    {
        WriteFile("a&b.png", Samples.Image(ImageFormat.Png));
        var result = Convert(new(), Folder);
        var path = Path.Combine(Folder, "r", "report.html");
        HtmlReport.Write(result, path, "削除しました。", [(@"C:\x.png", "理由")]);
        var html = File.ReadAllText(path);
        StringAssert.Contains(html, "a&amp;b.jpg");
        StringAssert.Contains(html, "削除しました。");
        StringAssert.Contains(html, "理由");
    }
}
