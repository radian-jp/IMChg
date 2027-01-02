using IMChg.Config;
using IMChg.Conversion;
using IMChg.Imaging;
using System.IO.Compression;

namespace IMChg.Tests;

/// <summary>名前が重複したときの、同じ画像かどうかの判定と、スキップ</summary>
[TestClass]
public class DuplicateFinderTests : TestBase
{
    private static readonly byte[] Png = Samples.Image(ImageFormat.Png);

    private static unsafe ImageSignature Sign(byte[] data)
    {
        using var buffer = new NativeBuffer(data.Length);
        data.CopyTo(buffer.Span);
        return new(buffer, MemoryGate.CreateDefault(), default);
    }

    private static Dictionary<string, string?> Find(List<PlanItem> conflicts)
    {
        DuplicateFinder.Find(conflicts, 4, null, default);
        return conflicts.ToDictionary(x => x.SourceName, x => x.SameAs);
    }

    [TestMethod]
    [DataRow(200, 150)]
    [DataRow(45, 27)]
    [DataRow(1400, 30)]
    public void 圧縮の形式が違っても同じ画像と分かる(int width, int height)
    {
        var png = Sign(Samples.Image(ImageFormat.Png, width, height));
        foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.WebP, ImageFormat.Avif, ImageFormat.Bmp, ImageFormat.Tiff })
            Assert.IsTrue(png.IsSimilar(Sign(Samples.Image(format, width, height))), $"{format} {png.Compare(Sign(Samples.Image(format, width, height)))}");
        Assert.IsFalse(png.IsSimilar(Sign(Samples.Image(ImageFormat.Png, width, height, noise: false))));
        Assert.IsFalse(png.IsSimilar(Sign(Samples.Image(ImageFormat.Png, width, height + 1))));
    }

    /// <summary>縮小して展開すると、縮小の方法が形式によって違うため、線の多い大きな画像で差ができる</summary>
    [TestMethod]
    [DataRow(1500, 2122)]
    [DataRow(1501, 1100)]
    public void 線の多い大きな画像も同じ画像と分かる(int width, int height)
    {
        var bmp = new byte[54 + width * height * 4];
        using (var writer = new BinaryWriter(new MemoryStream(bmp)))
        {
            writer.Write("BM"u8);
            foreach (var value in new[] { bmp.Length, 0, 54, 40, width, height, 1 | 32 << 16, 0, width * height * 4, 0, 0, 0, 0 })
                writer.Write(value);
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                    writer.Write(Math.Sin(x * x * 0.0008) * Math.Sin(y * y * 0.0005) > 0 ? 0xFF101010 : 0xFFF0F0F0);
        }
        var path = WriteFile("a.bmp", bmp);
        var config = new AppConfig { SkipIfNotSmaller = false, Rules = [new() { Input = ImageFormat.Bmp }] };
        Assert.AreEqual(1, Convert(config, path).Count(ItemStatus.Converted));
        var (a, b) = (Sign(bmp), Sign(File.ReadAllBytes(Path.Combine(Folder, "a.jpg"))));
        Assert.IsTrue(a.IsSimilar(b), $"{a.Compare(b)}");
    }

    [TestMethod]
    public void 一部だけが違う画像は別の画像とする()
    {
        // 200×150 の BMP の中央に、10×10 の四角を描く
        var bmp = Samples.Image(ImageFormat.Bmp);
        var changed = (byte[])bmp.Clone();
        var (offset, pixel) = (BitConverter.ToInt32(bmp, 10), BitConverter.ToInt16(bmp, 28) / 8);
        var stride = (200 * pixel + 3) / 4 * 4;
        for (var y = 70; y < 80; y++)
            changed.AsSpan(offset + y * stride + 100 * pixel, 10 * pixel).Fill(255);
        Assert.IsFalse(Sign(bmp).IsSimilar(Sign(changed)));
        Assert.IsFalse(Sign(Samples.Image(ImageFormat.Jpeg)).IsSimilar(Sign(changed)));
    }

    [TestMethod]
    public void 読み取れないものは中身が同じ場合だけ同じとする()
    {
        Assert.IsTrue(Sign([1, 2, 3]).IsSimilar(Sign([1, 2, 3])));
        Assert.IsFalse(Sign([1, 2, 3]).IsSimilar(Sign([1, 2, 4])));
        Assert.IsFalse(Sign([]).IsSimilar(Sign(Png)));
    }

    [TestMethod]
    public void すでにあるファイルか先に変換するものと比べる()
    {
        WriteFile("同じ.png", Png);
        WriteFile("同じ.JPG", Samples.Image(ImageFormat.Jpeg));
        WriteFile("違う.png", Png);
        WriteFile("違う.jpg", Samples.Image(ImageFormat.Jpeg, noise: false));
        WriteFile("壊れ.png", Png);
        WriteFile("壊れ.jpg", [9]);
        Directory.CreateDirectory(Path.Combine(Folder, "フォルダ.jpg"));
        WriteFile("フォルダ.png", Png);
        // すでにあるファイルがなければ、先の 1 つは変換する
        WriteFile("組.bmp", Samples.Image(ImageFormat.Bmp));
        WriteFile("組.png", Png);
        var config = new AppConfig { Rules = [new(), new() { Input = ImageFormat.Bmp }] };

        var same = Find(Plan(config, Folder).Conflicts);
        Assert.HasCount(6, same);
        Assert.AreEqual("同じ.jpg", same["同じ.png"]);
        Assert.AreEqual("組.bmp", same["組.png"]);
        Assert.HasCount(4, same.Values.Where(x => x == null).ToList());
    }

    [TestMethod]
    public void ZIPの中も同じフォルダのものと比べる()
    {
        var jpeg = Samples.Image(ImageFormat.Jpeg);
        var path = WriteZip("x.zip", CompressionLevel.Optimal, ("中/a.png", Png), (@"中\A.jpg", jpeg), ("b.jpg", jpeg), ("中/b.png", Png), ("c.png", Png), ("c.jpg", [1]));
        var config = new AppConfig { SkipIfNotSmaller = false, SkipArchiveIfNotSmaller = false };
        var (plan, conflicts) = Plan(config, path);
        var same = Find(conflicts);
        Assert.HasCount(2, same);
        Assert.AreEqual("a.jpg", same["a.png"]);
        Assert.IsNull(same["c.png"]);

        // スキップしたものは、作り直した ZIP にそのまま残る
        plan.Skip(conflicts.Where(x => x.SameAs != null).ToHashSet());
        var result = new ConversionEngine(plan, config).Run(default);
        plan.RestoreSkipped();
        Assert.AreEqual(2, result.Count(ItemStatus.Converted));
        using var zip = ZipFile.OpenRead(Path.Combine(Folder, "x_conv.zip"));
        CollectionAssert.AreEquivalent(new[] { "a.png", "A.jpg", "b.jpg", "b.jpg", "c_conv.jpg", "c.jpg" }, zip.Entries.Select(x => ArchiveSource.Split(x.FullName).Name).ToArray());
    }

    [TestMethod]
    public void スキップしたものは変換せず結果に理由を残す()
    {
        WriteFile("1/a.png", Png);
        WriteFile("1/a.jpg", Samples.Image(ImageFormat.Jpeg));
        WriteFile("2/b.png", Png);
        var config = new AppConfig { SkipIfNotSmaller = false };
        var (plan, conflicts) = Plan(config, Folder);
        Find(conflicts);
        plan.Skip(conflicts.ToHashSet());
        Assert.AreEqual(1, plan.ItemCount);
        Assert.HasCount(1, plan.Units);

        var result = new ConversionEngine(plan, config).Run(default);
        plan.RestoreSkipped();
        Assert.IsFalse(result.Canceled);
        Assert.AreEqual((1, 1), (result.Count(ItemStatus.Converted), result.Count(ItemStatus.Skipped)));
        Assert.AreEqual("a.jpg と同じ画像とみられるため、スキップしました", Item(result, "a.png").Message);
        Assert.AreEqual(1, OriginalFiles.Count(result).Count, "スキップしたものの元のファイルは、削除や移動の対象にしない");
        CollectionAssert.AreEqual(new[] { @"1\a.jpg", @"1\a.png", @"2\b.jpg", @"2\b.png" }, FileNames());
    }

    [TestMethod]
    public void 中断できる()
    {
        WriteFile("a.png", Png);
        WriteFile("a.jpg", Png);
        var conflicts = Plan(new(), Folder).Conflicts;
        Assert.ThrowsExactly<OperationCanceledException>(() => DuplicateFinder.Find(conflicts, 1, null, new CancellationToken(true)));
    }
}
