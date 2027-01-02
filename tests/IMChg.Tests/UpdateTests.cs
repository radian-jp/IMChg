using IMChg.Config;
using IMChg.Conversion;
using IMChg.Imaging;
using System.IO.Compression;

namespace IMChg.Tests;

/// <summary>名前が重複したときの「更新」</summary>
[TestClass]
public class UpdateTests : TestBase
{
    private static readonly byte[] Png = Samples.Image(ImageFormat.Png), Old = [1, 2, 3];
    private static readonly AppConfig Config = new() { SkipIfNotSmaller = false, SkipArchiveIfNotSmaller = false };

    private static ConversionResult Update(AppConfig config, string path)
    {
        var (plan, conflicts) = Plan(config, path);
        foreach (var item in conflicts)
        {
            Assert.IsNull(NameResolver.CheckUpdate(item, item.Scope.Items.Select(x => x.SourceName).ToHashSet()));
            item.UpdatesExisting = true;
        }
        NameResolver.PrepareUpdates(plan, config.Suffix);
        return new ConversionEngine(plan, config).Run(default);
    }

    private byte[] Read(string name) => File.ReadAllBytes(Path.Combine(Folder, name));

    [TestMethod]
    [DataRow(OriginalAction.Keep)]
    [DataRow(OriginalAction.Delete)]
    public void すでにあるファイルを_変換が終わってから置き換える(OriginalAction action)
    {
        WriteFile("a.png", Png);
        WriteFile("a.jpg", Old);
        WriteFile("b.png", Png);
        var result = Update(Config, Folder);
        CollectionAssert.AreEqual(new[] { "a.jpg", "a.png", "a_conv.jpg", "b.jpg", "b.png" }, FileNames());
        CollectionAssert.AreEqual(Old, Read("a.jpg"), "変換中は置き換えない");
        var converted = Read("a_conv.jpg");

        var updated = OriginalFiles.ApplyUpdates(result, useRecycleBin: false);
        Assert.AreEqual((1, 0), (updated.Done, updated.Errors.Count));
        Assert.AreEqual(action == OriginalAction.Delete ? 2 : 0, OriginalFiles.Process(result, action, "", useRecycleBin: false).Done);
        CollectionAssert.AreEqual(action == OriginalAction.Delete ? ["a.jpg", "b.jpg"] : new[] { "a.jpg", "a.png", "b.jpg", "b.png" }, FileNames());
        CollectionAssert.AreEqual(converted, Read("a.jpg"));
        Assert.AreEqual(0, OriginalFiles.ApplyUpdates(result, false).Done);
    }

    [TestMethod]
    public void 取り消すと_すでにあるファイルはそのまま残る()
    {
        WriteFile("a.png", Png);
        WriteFile("a.jpg", Old);
        WriteFile("b.jpeg", Samples.Image(ImageFormat.Jpeg));
        WriteFile("b.jpg", Old);
        var result = Update(new() { SkipIfNotSmaller = false, NormalizeExtensions = true }, Folder);
        Assert.AreEqual(2, OriginalFiles.GetUpdates(result).Count());
        Assert.AreEqual(0, OriginalFiles.Undo(result).Errors.Count);
        CollectionAssert.AreEqual(new[] { "a.jpg", "a.png", "b.jpeg", "b.jpg" }, FileNames());
        CollectionAssert.AreEqual(Old, Read("a.jpg"));
        CollectionAssert.AreEqual(Old, Read("b.jpg"));
    }

    [TestMethod]
    public void 拡張子だけを変える場合も置き換える()
    {
        var jpeg = Samples.Image(ImageFormat.Jpeg);
        WriteFile("b.jpeg", jpeg);
        WriteFile("b.jpg", Old);
        var result = Update(new() { NormalizeExtensions = true }, Folder);
        Assert.AreEqual(1, OriginalFiles.ApplyUpdates(result, false).Done);
        CollectionAssert.AreEqual(new[] { "b.jpg" }, FileNames());
        CollectionAssert.AreEqual(jpeg, Read("b.jpg"));
    }

    [TestMethod]
    public void 後から変更されたファイルと_変換できなかったものは置き換えない()
    {
        foreach (var name in new[] { "a", "b", "c", "d" })
        {
            WriteFile(name + ".png", name == "b" ? [9] : Png);
            WriteFile(name + ".jpg", Old);
        }
        var result = Update(Config, Folder);
        WriteFile("a.jpg", [7, 7]);
        File.Delete(Path.Combine(Folder, "c.jpg")); // なくなっていれば、その名前にするだけ
        OriginalFiles.Result updated;
        using (File.Open(Path.Combine(Folder, "d.jpg"), FileMode.Open, FileAccess.Read, FileShare.Read))
            updated = OriginalFiles.ApplyUpdates(result, false);
        Assert.AreEqual((1, 2), (updated.Done, updated.Errors.Count), string.Join("\n", updated.Errors));
        CollectionAssert.AreEqual(new byte[] { 7, 7 }, Read("a.jpg"));
        CollectionAssert.AreEqual(Old, Read("b.jpg"));
        CollectionAssert.AreEqual(Old, Read("d.jpg"));
        CollectionAssert.AreEqual(
            new[] { "a.jpg", "a.png", "a_conv.jpg", "b.jpg", "b.png", "c.jpg", "c.png", "d.jpg", "d.png", "d_conv.jpg" }, FileNames());
    }

    [TestMethod]
    public void ZIPの中では_古いほうを新しいZIPに入れない()
    {
        var path = WriteZip("x.zip", CompressionLevel.Optimal,
            (@"中\A.JPG", Old), ("中/a.png", Png), ("a.jpg", Old), ("b.png", [9]), ("b.jpg", Old), ("c.png", Png), ("c.jpg", Old), ("メモ.txt", Old));
        var original = File.ReadAllBytes(path);
        var result = Update(Config, path);
        Assert.AreEqual(2, result.Count(ItemStatus.Converted), result.Plan.Units[0].Message);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(path));

        using var zip = ZipFile.OpenRead(Path.Combine(Folder, "x_conv.zip"));
        var entries = zip.Entries.ToDictionary(x => x.FullName.Replace('\\', '/'), x => x.Length);
        CollectionAssert.AreEquivalent(new[] { "中/a.jpg", "a.jpg", "b.png", "b.jpg", "c.jpg", "メモ.txt" }, entries.Keys);
        Assert.AreEqual(3, entries["b.jpg"], "変換できなかったものは、古いほうを残す");
        Assert.IsGreaterThan(3, entries["中/a.jpg"]);
        Assert.IsGreaterThan(3, entries["c.jpg"]);
        Assert.AreEqual(0, OriginalFiles.GetUpdates(result).Count());
    }
}
