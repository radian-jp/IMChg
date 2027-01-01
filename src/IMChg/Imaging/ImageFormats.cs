namespace IMChg.Imaging;

/// <summary>画像の形式。1～6 は、rsimage の RSIFileFormat と同じ値（出力できる形式）</summary>
public enum ImageFormat
{
    Jpeg = 1,
    Png = 2,
    WebP = 3,
    Avif = 4,
    Tiff = 5,
    Bmp = 6,
    Gif = 7,
    Dds = 8,

    /// <summary>画像ではなく、ページごとの画像を入れた ZIP に変換する</summary>
    Pdf = 9
}

public static class ImageFormats
{
    /// <summary>変換元にできる形式</summary>
    public static ImageFormat[] Inputs { get; } =
        [ImageFormat.Png, ImageFormat.Bmp, ImageFormat.Tiff, ImageFormat.Gif, ImageFormat.Dds, ImageFormat.Jpeg, ImageFormat.WebP, ImageFormat.Avif, ImageFormat.Pdf];

    /// <summary>変換先にできる形式</summary>
    public static ImageFormat[] Outputs { get; } =
        [ImageFormat.Jpeg, ImageFormat.WebP, ImageFormat.Avif, ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Bmp];

    /// <summary>形式の拡張子。先頭のものを、出力するファイルに付ける</summary>
    public static string[] Extensions(this ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => [".jpg", ".jpeg"],
        ImageFormat.Png => [".png"],
        ImageFormat.WebP => [".webp"],
        ImageFormat.Avif => [".avif"],
        ImageFormat.Tiff => [".tif", ".tiff"],
        ImageFormat.Bmp => [".bmp"],
        ImageFormat.Gif => [".gif"],
        ImageFormat.Dds => [".dds"],
        ImageFormat.Pdf => [".pdf"],
        _ => []
    };

    public static string DisplayName(this ImageFormat format)
        => $"{format.ToString().ToUpperInvariant()} ({string.Join(", ", format.Extensions().Select(x => x[1..]))})";

    public static ImageFormat? FromExtension(string extension)
    {
        foreach (var format in Inputs)
        {
            if (format.Extensions().Contains(extension, StringComparer.OrdinalIgnoreCase))
                return format;
        }
        return null;
    }
}
