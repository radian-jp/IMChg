using IMChg.Config;
using IMChg.Conversion;
using IMChg.Imaging;
using System.IO.Compression;
using System.IO.Hashing;
using System.Text;

namespace IMChg.Tests;

/// <summary>7z と RAR の読み取り。ZIP は ConversionTests で確かめる</summary>
[TestClass]
public class ArchiveTests : TestBase
{
    private static byte[] Solid7z => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "data", "solid.7z"));

    private static readonly byte[] Png = Samples.Image(ImageFormat.Png);

    [TestMethod]
    public void ソリッドの7zをZIPにし_削除すると7zだけがなくなる()
    {
        WriteFile("x.7z", Solid7z);
        var result = Convert(new AppConfig { SkipIfNotSmaller = false, SkipArchiveIfNotSmaller = false }, Folder);
        Assert.AreEqual(20, result.Count(ItemStatus.Converted), string.Join("\n", result.Plan.Units.Select(x => x.Message)));
        CollectionAssert.AreEqual(new[] { "x.7z", "x.zip" }, FileNames());

        using (var archive = ZipFile.OpenRead(Path.Combine(Folder, "x.zip")))
        {
            CollectionAssert.AreEquivalent(
                Enumerable.Range(1, 20).Select(x => $"写真/{x}.jpg").Concat(["写真/", "空/", "説明.txt", "empty.txt"]).ToArray(),
                archive.Entries.Select(x => x.FullName).ToArray());
            using var reader = new StreamReader(archive.GetEntry("説明.txt")!.Open());
            Assert.AreEqual("memo\n", reader.ReadToEnd());
        }

        var processed = OriginalFiles.Process(result, OriginalAction.Delete, "", false);
        Assert.AreEqual(0, processed.Errors.Count);
        CollectionAssert.AreEqual(new[] { "x.zip" }, FileNames());
    }

    [TestMethod]
    public void ソリッドの7zは_1回だけ展開する()
    {
        // 1 件ごとに先頭から展開し直すと、読み取る量がファイルのサイズの何倍にもなる
        var data = Solid7z;
        var stream = new CountingStream(data);
        using var source = new SharpSource(stream, "7z");
        var buffer = new byte[1 << 16];
        foreach (var item in source.Read().Where(x => !x.IsDirectory))
        {
            using var content = source.OpenItem(item);
            while (content.Read(buffer) > 0) { }
        }
        Assert.IsLessThan(data.Length * 2L, stream.Count);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RARのShift_JISの名前を読む(bool solid)
    {
        var text = new byte[17 << 20]; // メモリに置かずにコピーする大きさ
        new Random(1).NextBytes(text);
        WriteFile("x.rar", Rar(solid, 0, 0, (@"写真\表示ソフト能力.png", Png), ("大きいｱｲｳ.dat", text), ("予定.png", Png)));
        var result = Convert(new AppConfig { SkipIfNotSmaller = false, SkipArchiveIfNotSmaller = false }, Folder);
        Assert.AreEqual(2, result.Count(ItemStatus.Converted), string.Join("\n", result.Plan.Units.Select(x => x.Message)));

        using var archive = ZipFile.OpenRead(Path.Combine(Folder, "x.zip"));
        CollectionAssert.AreEqual(new[] { "写真/表示ソフト能力.jpg", "大きいｱｲｳ.dat", "予定.jpg" }, archive.Entries.Select(x => x.FullName).ToArray());
        using var stream = archive.Entries[1].Open();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        CollectionAssert.AreEqual(text, copy.ToArray());
        Assert.AreEqual(new DateTime(2020, 1, 2, 4, 4, 6), archive.Entries[0].LastWriteTime.DateTime);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RARの中で名前が重複する画像も見比べる(bool solid)
    {
        WriteFile("x.rar", Rar(solid, 0, 0, ("a.png", Png), ("a.jpg", Samples.Image(ImageFormat.Jpeg)), ("b.png", Png), ("b.jpg", [1])));
        var conflicts = Plan(new(), Folder).Conflicts;
        DuplicateFinder.Find(conflicts, 2, null, default);
        CollectionAssert.AreEqual(new[] { "a.jpg", null }, conflicts.Select(x => x.SameAs).ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RARの中の画像を更新する(bool solid)
    {
        WriteFile("x.rar", Rar(solid, 0, 0, ("a.jpg", [1, 2]), ("b.jpg", [3, 4]), ("a.png", Png), ("b.png", [5]), ("c.txt", [6])));
        var config = new AppConfig { SkipIfNotSmaller = false, SkipArchiveIfNotSmaller = false };
        var (plan, conflicts) = Plan(config, Folder);
        conflicts.ForEach(x => x.UpdatesExisting = true);
        NameResolver.PrepareUpdates(plan, "_conv");
        var result = new ConversionEngine(plan, config).Run(default);
        Assert.AreEqual(1, result.Count(ItemStatus.Converted), result.Plan.Units[0].Message);
        using var zip = ZipFile.OpenRead(Path.Combine(Folder, "x.zip"));
        CollectionAssert.AreEquivalent(new[] { "a.jpg", "b.jpg", "b.png", "c.txt" }, zip.Entries.Select(x => x.FullName).ToArray());
        Assert.IsGreaterThan(2, zip.GetEntry("a.jpg")!.Length);
        using var stream = zip.GetEntry("b.jpg")!.Open();
        Assert.AreEqual(3, stream.ReadByte());
    }

    [TestMethod]
    public void 同じ名前のZIPがある場合は_別の名前にする()
    {
        WriteFile("x.rar", Rar(false, 0, 0, ("a.png", Png)));
        WriteFile("x.7z", Solid7z);
        var zip = WriteFile("x.zip", [1, 2, 3]);
        Convert(new AppConfig { SkipIfNotSmaller = false, SkipArchiveIfNotSmaller = false, IncludeZip = true }, Path.Combine(Folder, "x.rar"), Path.Combine(Folder, "x.7z"));
        CollectionAssert.AreEqual(new[] { "x.7z", "x.rar", "x.zip", "x_conv(2).zip", "x_conv.zip" }, FileNames());
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, File.ReadAllBytes(zip));
    }

    [TestMethod]
    public void 変換しない画像は_元のまま残す()
    {
        var broken = Encoding.ASCII.GetBytes("画像ではない");
        WriteFile("x.rar", Rar(true, 0, 0, ("a.png", broken), ("b.png", Png)));
        WriteFile("y.rar", Rar(true, 0, 0, ("a.png", broken)));
        var result = Convert(new AppConfig { SkipIfNotSmaller = false, SkipArchiveIfNotSmaller = false }, Folder);
        // y.rar は、変換できた画像がないため作らない
        CollectionAssert.AreEqual(new[] { "x.rar", "x.zip", "y.rar" }, FileNames());
        using var archive = ZipFile.OpenRead(Path.Combine(Folder, "x.zip"));
        CollectionAssert.AreEqual(new[] { "a.png", "b.jpg" }, archive.Entries.Select(x => x.FullName).ToArray());
        using var copy = new MemoryStream();
        using (var stream = archive.Entries[0].Open())
            stream.CopyTo(copy);
        CollectionAssert.AreEqual(broken, copy.ToArray());
    }

    [TestMethod]
    public void 読めない圧縮ファイルは_理由を表示して何も作らない()
    {
        WriteFile("1分割.rar", Rar(false, 1, 0, ("a.png", Png)));
        WriteFile("2暗号.rar", Rar(false, 0, 4, ("a.png", Png)));
        WriteFile("3不正.rar", [1, 2, 3]);
        WriteFile("4不正.7z", Solid7z[..1000]);
        var (plan, _) = Plan(new AppConfig(), Folder);
        Assert.AreEqual(0, plan.Units.Count);
        var messages = plan.Errors.Select(x => x.Message).ToArray();
        Assert.AreEqual(4, messages.Length);
        StringAssert.Contains(messages[0], "分割");
        StringAssert.Contains(messages[1], "パスワード");
        StringAssert.Contains(messages[2], "RAR を読み取れません");
        StringAssert.Contains(messages[3], "7z");

        // 名前の一覧は読めるが、中身が壊れている
        var damaged = Solid7z;
        for (var i = 5000; i < 5200; i++)
            damaged[i] ^= 0x55;
        var path = WriteFile("sub/x.7z", damaged);
        var rar = Rar(false, 0, 0, ("a.png", Png));
        rar[^30] ^= 0x55;
        WriteFile("sub/y.rar", rar);
        var result = Convert(new AppConfig { SkipIfNotSmaller = false, SkipArchiveIfNotSmaller = false }, Path.GetDirectoryName(path)!);
        Assert.IsTrue(result.Plan.Units.All(x => x.Status == ItemStatus.Failed));
        Assert.AreEqual(2, result.Plan.Units.Count);
        Assert.AreEqual(2, Directory.GetFiles(Path.GetDirectoryName(path)!).Length);
        Assert.AreEqual(0, OriginalFiles.Count(result).Count);
    }

    /// <summary>無圧縮の、古い形式（4.x）の RAR を作る。名前は Shift_JIS だけを記録する</summary>
    private static byte[] Rar(bool solid, int archiveFlags, int fileFlags, params (string Name, byte[] Data)[] files)
    {
        using var stream = new MemoryStream();
        stream.Write([0x52, 0x61, 0x72, 0x21, 0x1a, 0x07, 0x00]);
        WriteHeader(0x73, archiveFlags | (solid ? 8 : 0), new byte[6]);
        foreach (var (index, (name, data)) in files.Index())
        {
            var nameBytes = Encoding.GetEncoding(932).GetBytes(name);
            using var body = new MemoryStream();
            var writer = new BinaryWriter(body);
            writer.Write(data.Length);
            writer.Write(data.Length);
            writer.Write((byte)2); // Windows
            writer.Write(Crc32.HashToUInt32(data));
            writer.Write(0x50222083); // 2020/01/02 04:04:06
            writer.Write((byte)20);
            writer.Write((byte)0x30); // 無圧縮
            writer.Write((ushort)nameBytes.Length);
            writer.Write(0x20);
            writer.Write(nameBytes);
            WriteHeader(0x74, 0x8000 | fileFlags | (solid && index > 0 ? 0x10 : 0), body.ToArray());
            stream.Write(data);
        }
        WriteHeader(0x7b, 0x4000, []);
        return stream.ToArray();

        void WriteHeader(byte type, int flags, byte[] body)
        {
            byte[] header = [type, .. BitConverter.GetBytes((ushort)flags), .. BitConverter.GetBytes((ushort)(7 + body.Length)), .. body];
            stream.Write(BitConverter.GetBytes((ushort)Crc32.HashToUInt32(header)));
            stream.Write(header);
        }
    }

    private sealed class CountingStream(byte[] data) : MemoryStream(data)
    {
        public long Count { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            Count += read;
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            var read = base.Read(buffer);
            Count += read;
            return read;
        }

        public override int ReadByte()
        {
            Count++;
            return base.ReadByte();
        }
    }
}
