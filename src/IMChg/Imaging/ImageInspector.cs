using System.Buffers.Binary;

namespace IMChg.Imaging;

/// <param name="Format">ファイルの中身から調べた形式。分からない場合は null</param>
/// <param name="IsAnimated">複数のフレームがある</param>
/// <param name="MayHaveAlpha">透過している画素があるかもしれない</param>
/// <param name="MayHaveIcc">ICC プロファイルが付いているかもしれない</param>
internal readonly record struct ImageTraits(ImageFormat? Format, bool IsAnimated, bool MayHaveAlpha, bool MayHaveIcc);

/// <summary>
/// 画素を展開せずに、変換してよいかを決めるための特徴を調べる
/// </summary>
internal static class ImageInspector
{
    public static ImageTraits Inspect(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith("\x89PNG\r\n\x1a\n"u8) || data is [0x89, 0x50, 0x4E, 0x47, ..])
            return InspectPng(data);
        if (data is [0xFF, 0xD8, 0xFF, ..])
            return new(ImageFormat.Jpeg, false, false, true);
        if (data.StartsWith("GIF8"u8))
            return InspectGif(data);
        if (data.Length >= 21 && data.StartsWith("RIFF"u8) && data[8..].StartsWith("WEBP"u8))
            return InspectWebP(data);
        if (data.StartsWith("BM"u8))
            return new(ImageFormat.Bmp, false, data.Length >= 30 && data[28] is 16 or 32, false);
        if (data.StartsWith("II*\0"u8) || data.StartsWith("MM\0*"u8) || data.StartsWith("II+\0"u8) || data.StartsWith("MM\0+"u8))
            return new(ImageFormat.Tiff, false, true, true); // ページ数は rsimage で調べる
        if (data.StartsWith("DDS "u8))
            return new(ImageFormat.Dds, false, true, false);
        if (data.Length >= 16 && data[4..].StartsWith("ftyp"u8))
        {
            var size = (int)Math.Clamp(BinaryPrimitives.ReadUInt32BigEndian(data), 16, (uint)Math.Min(data.Length, 256));
            var brands = data[8..size];
            if (brands.IndexOf("avif"u8) >= 0 || brands.IndexOf("avis"u8) >= 0)
                return new(ImageFormat.Avif, brands.StartsWith("avis"u8), true, true);
        }
        return new(null, false, true, true);
    }

    private static ImageTraits InspectPng(ReadOnlySpan<byte> data)
    {
        bool animated = false, alpha = data.Length > 25 && data[25] is 4 or 6, icc = false;
        var position = 8;
        while (position + 12 <= data.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
            var type = data.Slice(position + 4, 4);
            if (type.SequenceEqual("IDAT"u8) || length > data.Length - position - 12)
                break;
            if (type.SequenceEqual("tRNS"u8))
                alpha = true;
            else if (type.SequenceEqual("iCCP"u8))
                icc = true;
            else if (type.SequenceEqual("acTL"u8) && length >= 4)
                animated = BinaryPrimitives.ReadUInt32BigEndian(data[(position + 8)..]) > 1;
            position += (int)length + 12;
        }
        return new(ImageFormat.Png, animated, alpha, icc);
    }

    private static ImageTraits InspectWebP(ReadOnlySpan<byte> data)
    {
        var type = data.Slice(12, 4);
        if (type.SequenceEqual("VP8X"u8))
            return new(ImageFormat.WebP, (data[20] & 0x02) != 0, (data[20] & 0x10) != 0, (data[20] & 0x20) != 0);
        return new(ImageFormat.WebP, false, type.SequenceEqual("VP8L"u8), false);
    }

    private static ImageTraits InspectGif(ReadOnlySpan<byte> data)
    {
        var frames = 0;
        var alpha = false;
        if (data.Length >= 13)
        {
            var position = 13 + ColorTableSize(data[10]);
            while (position < data.Length && frames < 2)
            {
                if (data[position] == 0x2C && position + 10 < data.Length)
                {
                    frames++;
                    position += 10 + ColorTableSize(data[position + 9]) + 1;
                }
                else if (data[position] == 0x21 && position + 3 < data.Length)
                {
                    if (data[position + 1] == 0xF9 && (data[position + 3] & 1) != 0)
                        alpha = true;
                    position += 2;
                }
                else
                {
                    break;
                }

                // データのブロックを、長さ 0 のものまで読み飛ばす
                while (position < data.Length && data[position] != 0)
                    position += data[position] + 1;
                position++;
            }
        }
        return new(ImageFormat.Gif, frames > 1, alpha, true);

        static int ColorTableSize(byte flags) => (flags & 0x80) != 0 ? 3 << ((flags & 7) + 1) : 0;
    }
}
