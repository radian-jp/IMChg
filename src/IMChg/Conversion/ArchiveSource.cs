using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Common.Rar;
using SharpCompress.Readers;
using System.IO.Compression;
using System.Text;

namespace IMChg.Conversion;

/// <summary>圧縮ファイルの中の項目 1 件</summary>
/// <param name="Index">項目の番号（0 から）</param>
/// <param name="FullName">フォルダを含む名前</param>
internal sealed record ArchiveItem(int Index, string FullName, long Length)
{
    /// <summary>圧縮後のサイズ。分からない場合は、展開後のサイズ</summary>
    public long CompressedLength { get; init; } = Length;

    /// <summary>記録されていない場合は null</summary>
    public uint? Crc32 { get; init; }
    public DateTimeOffset LastWriteTime { get; init; }
    public int ExternalAttributes { get; init; }
    public string Comment { get; init; } = "";
    public bool IsDirectory { get; init; }
}

/// <summary>
/// 圧縮ファイルの読み取り。ZIP、7z、RAR の違いを吸収する
/// </summary>
internal abstract class ArchiveSource : IDisposable
{
    /// <summary>名前の文字コードが記録されていない項目の文字コード（Shift_JIS）</summary>
    protected static readonly Encoding NameEncoding;

    static ArchiveSource()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        NameEncoding = Encoding.GetEncoding(932);
    }

    public IReadOnlyList<ArchiveItem> Items { get; protected init; } = [];
    public string Comment { get; protected init; } = "";

    /// <summary>変換できない理由。変換できる場合は null</summary>
    public string? Problem { get; protected init; }

    /// <summary>
    /// 前から順に 1 回だけ読む必要がある。ソリッド形式は、途中の項目を読むために、その前をすべて展開するため、
    /// 読み直すと、項目の数の 2 乗で遅くなる
    /// </summary>
    public abstract bool IsSequential { get; }

    /// <summary>読む順番に、項目を返す</summary>
    public abstract IEnumerable<ArchiveItem> Read();

    /// <summary>項目の中身を読む。<see cref="IsSequential"/> の場合は、<see cref="Read"/> が返した直後のものだけを読める</summary>
    public abstract Stream OpenItem(ArchiveItem item);

    public abstract void Dispose();

    /// <returns>「ZIP」「7z」「RAR」。対応する圧縮ファイルではない場合は null</returns>
    public static string? GetKind(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".zip" => "ZIP",
        ".7z" => "7z",
        ".rar" => "RAR",
        _ => null
    };

    /// <summary>作り直したものを、元の名前に置き換えられるか。7z、RAR、PDF は、ZIP にするため、名前が変わる</summary>
    public static bool CanRebuild(string path) => GetKind(path) == "ZIP";

    public static ArchiveSource Open(string path)
        => GetKind(path) is { } kind and not "ZIP" ? Open(path, x => new SharpSource(x, kind)) : OpenZip(path);

    /// <summary>拡張子に関係なく、ZIP として開く</summary>
    public static ArchiveSource OpenZip(string path) => Open(path, x => new ZipSource(x));

    private static ArchiveSource Open(string path, Func<Stream, ArchiveSource> create)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        try
        {
            return create(stream);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>圧縮ファイルか PDF を読み取れなかった理由</summary>
    public static string Describe(Exception ex, string path) => ex switch
    {
        CryptographicException => PasswordProblem(GetKind(path)!),
        IncompleteArchiveException => $"分割されているか、途中で切れている {GetKind(path)} には対応していません",
        IOException or UnauthorizedAccessException or NotSupportedException => ex.Message,
        InvalidDataException => $"{GetKind(path) ?? "PDF"} を読み取れません。壊れている可能性があります（{ex.Message}）",
        // SharpCompress は、中身が壊れていると、さまざまな例外を出す
        _ => $"{GetKind(path) ?? "PDF"} を読み取れません。壊れているか、対応していない形式です（{ex.Message}）"
    };

    protected static string PasswordProblem(string kind) => $"パスワード付きの {kind} には対応していません";

    /// <summary>項目の名前を、フォルダとファイル名に分ける</summary>
    public static (string Folder, string Name) Split(string fullName)
    {
        var index = fullName.LastIndexOfAny(['/', '\\']);
        return (fullName[..(index + 1)], fullName[(index + 1)..]);
    }
}

internal sealed class ZipSource : ArchiveSource
{
    private readonly ZipArchive _archive;

    public ZipSource(Stream stream)
    {
        _archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false, NameEncoding);
        Items = [.. _archive.Entries.Select((x, i) => new ArchiveItem(i, x.FullName, x.Length)
        {
            CompressedLength = x.CompressedLength,
            Crc32 = x.Crc32,
            LastWriteTime = x.LastWriteTime,
            ExternalAttributes = x.ExternalAttributes,
            Comment = x.Comment,
            IsDirectory = x.Length == 0 && x.FullName.EndsWith('/')
        })];
        Comment = _archive.Comment;
        if (_archive.Entries.Any(x => x.IsEncrypted))
            Problem = PasswordProblem("ZIP");
    }

    public override bool IsSequential => false;
    public override IEnumerable<ArchiveItem> Read() => Items;
    public override Stream OpenItem(ArchiveItem item) => _archive.Entries[item.Index].Open();
    public override void Dispose() => _archive.Dispose();
}

/// <summary>SharpCompress で読む、7z と RAR</summary>
internal sealed class SharpSource : ArchiveSource
{
    private readonly Stream _stream;
    private readonly IArchive _archive;
    private readonly List<IArchiveEntry> _entries;
    private Func<Stream>? _openCurrent;

    public SharpSource(Stream stream, string kind)
    {
        _stream = stream;
        // 既定の文字コードは UTF-8 で、Unicode の名前を持たない古い RAR の日本語が化ける。
        // EnableParallelism は、上限を指定できず全コアを使うため、有効にしない
        var options = new ReaderOptions
        {
            LeaveStreamOpen = true,
            EnableParallelism = false,
            ArchiveEncoding = new ArchiveEncoding { Default = NameEncoding }
        };
        // ファイルのパスを渡すと、分割されたほかのファイルも開くため、ストリームを渡す
        _archive = kind == "RAR" ? RarArchive.OpenArchive(stream, options) : SevenZipArchive.OpenArchive(stream, options);
        _entries = [.. _archive.Entries];
        Items = [.. _entries.Select(CreateItem)];

        if (_archive.Volumes.OfType<RarVolume>().Any(x => x.IsMultiVolume))
            Problem = "分割された RAR には対応していません";
        else if (_entries.Any(x => x.IsEncrypted))
            Problem = PasswordProblem(kind);
        else if (_entries.OfType<RarArchiveEntry>().Any(x => x.IsRedir))
            Problem = "リンクや、重複を省いたファイルを含む RAR には対応していません";
    }

    private static ArchiveItem CreateItem(IArchiveEntry entry, int index)
    {
        var name = (entry.Key ?? "").Replace('\\', '/');
        if (entry.IsDirectory && !name.EndsWith('/'))
            name += '/';
        // ZIP に記録できる範囲にする
        var time = entry.LastModifiedTime ?? DateTime.Now;
        time = time.Year < 1980 ? new DateTime(1980, 1, 1) : time.Year > 2107 ? new DateTime(2107, 12, 31) : time;
        return new(index, name, entry.Size)
        {
            Crc32 = entry.IsDirectory ? null : (uint?)entry.Crc,
            LastWriteTime = time,
            // RAR は、作った OS によって意味が違うため、引き継がない。0x8000 は、上位に UNIX の属性があることを示す 7z 独自の値
            ExternalAttributes = entry is SevenZipArchiveEntry { Attrib: { } attributes } ? attributes & ~0x8000 : entry.IsDirectory ? 0x10 : 0,
            IsDirectory = entry.IsDirectory
        };
    }

    public override bool IsSequential => true;

    public override IEnumerable<ArchiveItem> Read()
    {
        // ソリッドではない RAR は、ExtractAllEntries を使えない
        if (_archive is RarArchive && !_archive.IsSolid)
        {
            foreach (var item in Items)
            {
                _openCurrent = _entries[item.Index].OpenEntryStream;
                yield return item;
            }
            yield break;
        }

        // 一覧と同じ順番とは限らないため、名前で探す。同じ名前が複数あることもある
        var indexes = new Dictionary<string, Queue<int>>();
        for (var i = 0; i < _entries.Count; i++)
        {
            var key = _entries[i].Key ?? "";
            if (!indexes.TryGetValue(key, out var queue))
                indexes[key] = queue = new();
            queue.Enqueue(i);
        }
        var count = 0;
        using var reader = _archive.ExtractAllEntries();
        while (reader.MoveToNextEntry())
        {
            if (!indexes.TryGetValue(reader.Entry.Key ?? "", out var queue) || !queue.TryDequeue(out var index) || _entries[index].Size != reader.Entry.Size)
                throw new InvalidDataException("項目の一覧と中身が合いません");
            _openCurrent = reader.OpenEntryStream;
            yield return Items[index];
            count++;
        }
        if (count != Items.Count)
            throw new InvalidDataException("最後まで読み取れませんでした");
    }

    public override Stream OpenItem(ArchiveItem item) => item.Length == 0 ? Stream.Null : _openCurrent!();

    public override void Dispose()
    {
        _archive.Dispose();
        _stream.Dispose();
    }
}
