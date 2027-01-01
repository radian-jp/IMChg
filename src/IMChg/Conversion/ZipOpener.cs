using System.IO.Compression;
using System.Text;

namespace IMChg.Conversion;

internal static class ZipOpener
{
    /// <summary>名前が UTF-8 と記録されていない項目の文字コード（Shift_JIS）</summary>
    private static readonly Encoding NameEncoding;

    static ZipOpener()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        NameEncoding = Encoding.GetEncoding(932);
    }

    public static ZipArchive Open(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        try
        {
            return new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false, NameEncoding);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>項目の名前を、フォルダとファイル名に分ける</summary>
    public static (string Folder, string Name) Split(string fullName)
    {
        var index = fullName.LastIndexOfAny(['/', '\\']);
        return (fullName[..(index + 1)], fullName[(index + 1)..]);
    }
}
