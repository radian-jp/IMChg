using IMChg.Config;
using IMChg.Conversion;
using IMChg.Imaging;
using SkiaSharp;
using System.IO.Compression;

namespace IMChg.Tests;

[TestClass]
public class PdfTests : TestBase
{
    private const int Padding = 3_000_000;

    private static AppConfig CreateConfig(ImageFormat output = ImageFormat.Jpeg)
        => new() { Rules = [new(), new() { Input = ImageFormat.Pdf, Output = output }] };

    private static (double, double, string)[] Pages(int count)
        => [.. Enumerable.Range(0, count).Select(i => (72.0, 144.0, i % 3 == 0 ? "1 0 0" : i % 3 == 1 ? "0 1 0" : "0 0 1"))];

    [TestMethod]
    [DataRow(200, ImageFormat.Jpeg, ".jpg")]
    [DataRow(300, ImageFormat.WebP, ".webp")]
    [DataRow(400, ImageFormat.Png, ".png")]
    public void PDFのページを_順番どおりに画像にしてZIPに入れる(int dpi, ImageFormat output, string extension)
    {
        var path = WriteFile("本.pdf", Samples.Pdf(Pages(40), Padding));
        File.SetLastWriteTime(path, new DateTime(2020, 1, 2, 3, 4, 6));
        var config = CreateConfig(output);
        config.PdfDpi = dpi;
        config.Threads = 4;
        var result = Convert(config, Folder);
        Assert.AreEqual(40, result.Count(ItemStatus.Converted), result.Plan.Units.Single().Message);
        CollectionAssert.AreEqual(new[] { "本.pdf", "本.zip" }, FileNames());
        Assert.AreEqual(new DateTime(2020, 1, 2, 3, 4, 6), File.GetLastWriteTime(Path.Combine(Folder, "本.zip")));

        using var archive = ZipFile.OpenRead(Path.Combine(Folder, "本.zip"));
        CollectionAssert.AreEqual(Enumerable.Range(1, 40).Select(x => $"{x:D3}{extension}").ToArray(), archive.Entries.Select(x => x.FullName).ToArray());
        for (var i = 0; i < 40; i++)
        {
            using var stream = archive.Entries[i].Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            using var bitmap = SKBitmap.Decode(memory.ToArray());
            Assert.AreEqual((dpi, dpi * 2), (bitmap.Width, bitmap.Height));
            var color = bitmap.GetPixel(dpi / 2, dpi);
            byte[] values = [color.Red, color.Green, color.Blue];
            for (var c = 0; c < 3; c++)
                Assert.IsTrue(c == i % 3 ? values[c] > 240 : values[c] < 15, $"{i + 1} ページの色が違います（{color}）");
        }
    }

    [TestMethod]
    public void PDFのルールがなければ_何もしない()
    {
        WriteFile("a.pdf", Samples.Pdf(Pages(1), Padding));
        Assert.AreEqual(0, Plan(new AppConfig(), Folder).Plan.Units.Count);

        // 圧縮ファイルの中の PDF は、そのまま残す
        WriteZip("x.zip", CompressionLevel.NoCompression, ("a.pdf", Samples.Pdf(Pages(1))), ("b.png", Samples.Image(ImageFormat.Png)));
        File.Delete(Path.Combine(Folder, "a.pdf"));
        Assert.AreEqual(1, Convert(CreateConfig(), Folder).Count(ItemStatus.Converted));
        using var archive = ZipFile.OpenRead(Path.Combine(Folder, "x_conv.zip"));
        CollectionAssert.AreEqual(new[] { "a.pdf", "b.jpg" }, archive.Entries.Select(x => x.FullName).ToArray());
    }

    [TestMethod]
    public void 小さくならないPDFは_設定をオフにした場合だけ変換する()
    {
        WriteFile("a.pdf", Samples.Pdf(Pages(3)));
        WriteFile("a.zip", [1]); // すでにあるファイル
        var config = CreateConfig();
        var result = Convert(config, Folder);
        Assert.AreEqual(3, result.Count(ItemStatus.NotSmaller));
        Assert.AreEqual(0, OriginalFiles.Count(result).Count);
        CollectionAssert.AreEqual(new[] { "a.pdf", "a.zip" }, FileNames());

        config.SkipArchiveIfNotSmaller = false;
        result = Convert(config, Folder);
        Assert.AreEqual(3, result.Count(ItemStatus.Converted));
        CollectionAssert.AreEqual(new[] { "a.pdf", "a.zip", "a_conv.zip" }, FileNames());
        using var writer = new StringWriter();
        HtmlReport.Write(result, writer, "", []);
        StringAssert.Contains(writer.ToString(), "2 ページ");
    }

    [TestMethod]
    public void 変換した後に_取り消しと削除ができる()
    {
        WriteFile("a.pdf", Samples.Pdf(Pages(3), Padding));
        Assert.AreEqual(0, OriginalFiles.Undo(Convert(CreateConfig(), Folder)).Errors.Count);
        CollectionAssert.AreEqual(new[] { "a.pdf" }, FileNames());

        var processed = OriginalFiles.Process(Convert(CreateConfig(), Folder), OriginalAction.Delete, "", useRecycleBin: false);
        Assert.AreEqual((1, 0), (processed.Done, processed.Errors.Count));
        CollectionAssert.AreEqual(new[] { "a.zip" }, FileNames());
    }

    [TestMethod]
    public void 読めないPDFは_理由を表示して何も作らない()
    {
        WriteFile("broken.pdf", [1, 2, 3]);
        WriteFile("empty.pdf", []);
        WriteFile("image.pdf", Samples.Image(ImageFormat.Png));
        WriteFile("locked.pdf", Samples.Pdf(Pages(1), encrypted: true));
        var plan = Plan(CreateConfig(), Folder).Plan;
        Assert.AreEqual(0, plan.Units.Count);
        Assert.AreEqual(4, plan.Errors.Count);
        StringAssert.Contains(plan.Errors.Single(x => x.Path.EndsWith("locked.pdf")).Message, "パスワード");
        StringAssert.Contains(plan.Errors.Single(x => x.Path.EndsWith("image.pdf")).Message, "中身が PDF ではありません");
    }

    [TestMethod]
    public void 変換できないページがあれば_ZIPを作らない()
    {
        // 調べた後で、出力の設定を使えない値にして、失敗させる
        WriteFile("a.pdf", Samples.Pdf(Pages(5), Padding));
        var config = CreateConfig();
        var plan = Plan(config, Folder).Plan;
        config.Rules[1].Output = (ImageFormat)99;
        var result = new ConversionEngine(plan, config).Run(CancellationToken.None);
        Assert.AreEqual(5, result.Count(ItemStatus.Failed));
        StringAssert.Contains(result.Plan.Units.Single().Message, "1 ページ目");
        Assert.AreEqual(0, OriginalFiles.Count(result).Count);
        CollectionAssert.AreEqual(new[] { "a.pdf" }, FileNames());
    }

    [TestMethod]
    public void 中断すると_途中のZIPを残さない()
    {
        WriteFile("a.pdf", Samples.Pdf(Pages(200), Padding));
        var config = CreateConfig();
        config.Threads = 2;
        using var cancellation = new CancellationTokenSource();
        var engine = new ConversionEngine(Plan(config, Folder).Plan, config);
        var task = Task.Run(() => engine.Run(cancellation.Token));
        SpinWait.SpinUntil(() => Volatile.Read(ref engine.Progress.DoneCount) > 3, 10000);
        cancellation.Cancel();
        Assert.IsTrue(task.Wait(10000));
        Assert.IsTrue(task.Result.Canceled);
        CollectionAssert.AreEqual(new[] { "a.pdf" }, FileNames());
    }

    [TestMethod]
    public void 大きいページは_上限に収める()
    {
        var path = WriteFile("a.pdf", Samples.Pdf([(1600, 2400, "1 0 0"), (14400, 1, "1 0 0"), (595.28, 841.89, "1 0 0")]));
        using var document = PdfDocument.Open(path);
        Assert.AreEqual((4000u, 6000u), document.GetPageSize(0, 200));
        Assert.AreEqual((12000u, 1u), document.GetPageSize(1, 400));
        Assert.AreEqual((1654u, 2339u), document.GetPageSize(2, 200));
    }
}
