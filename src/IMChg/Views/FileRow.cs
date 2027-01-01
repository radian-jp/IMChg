using IMChg.Conversion;
using IMChg.Common;
using IMChg.Imaging;

namespace IMChg.Views;

/// <summary>ファイル一覧の 1 行</summary>
public sealed record FileRow(string Path, string Name, string Kind, string Folder)
{
    /// <returns>登録できないもの（対応していない形式、存在しないもの）は null</returns>
    public static FileRow? Create(string path)
    {
        try
        {
            path = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
            var name = System.IO.Path.GetFileName(path) is { Length: > 0 } x ? x : path;
            var folder = System.IO.Path.GetDirectoryName(path) ?? "";
            if (Directory.Exists(path))
                return new(path, name, "フォルダ", folder);
            if (!File.Exists(path))
                return null;

            var extension = System.IO.Path.GetExtension(path);
            if (ArchiveSource.GetKind(path) is { } kind)
                return new(path, name, kind, folder);
            return ImageFormats.FromExtension(extension) is { } format ? new(path, name, format.ToString().ToUpperInvariant(), folder) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>重複を除いて加え、名前順に並べる</summary>
    public static List<FileRow> Merge(IEnumerable<FileRow> current, IEnumerable<FileRow> added)
        => [.. current.Concat(added)
            .DistinctBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x.Name, NaturalStringComparer.Shared)
            .ThenBy(x => x.Path, NaturalStringComparer.Shared)];
}
