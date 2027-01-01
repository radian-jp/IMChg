using IMChg.Imaging;
using System.Buffers.Binary;
using System.Text;
using static IMChg.Imaging.RsImage;

namespace IMChg.Tests;

/// <summary>テストと性能測定に使うファイルを、コードで作る</summary>
internal static unsafe class Samples
{
    /// <param name="noise">写真のように、PNG では小さくなりにくくする</param>
    public static byte[] Image(ImageFormat format, int width = 200, int height = 150, bool transparent = false, bool noise = true, int seed = 1, bool lossless = false)
    {
        var random = new Random(seed);
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 4;
                var n = noise ? random.Next(24) : 0;
                pixels[i] = (byte)(noise ? (x * 200 / width) + n : 80);
                pixels[i + 1] = (byte)(noise ? (y * 200 / height) + n : 120);
                pixels[i + 2] = (byte)(noise ? ((x + y) * 200 / (width + height)) + n : 160);
                pixels[i + 3] = (byte)(transparent && x < width / 2 ? 0 : 255);
            }
        }
        var options = new RSIEncodeOptions { struct_size = (uint)sizeof(RSIEncodeOptions), format = (int)format, lossless = lossless ? 1 : 0 };
        RSIEncodedData output;
        fixed (byte* p = pixels)
        {
            var source = new RSIPixels { data = p, size = (nuint)pixels.Length, width = (uint)width, height = (uint)height };
            var result = rsimage_encode_memory(&source, &options, null, &output);
            if (result != RSIResult.Ok)
                throw new InvalidOperationException(result.ToString());
        }
        using var buffer = new NativeBuffer(output);
        return buffer.Span.ToArray();
    }

    public static byte[] Gif(int frames)
    {
        var data = new List<byte>(Encoding.ASCII.GetBytes("GIF89a"));
        data.AddRange([1, 0, 1, 0, 0x80, 0, 0, 0, 0, 0, 255, 255, 255]);
        for (var i = 0; i < frames; i++)
        {
            data.AddRange([0x21, 0xF9, 4, 0, 10, 0, 0, 0]);
            data.AddRange([0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x44, 1, 0]);
        }
        data.Add(0x3B);
        return [.. data];
    }

    /// <summary>1×1 のグレースケールのページを並べた TIFF</summary>
    public static byte[] Tiff(int pages)
    {
        var tags = new (ushort Tag, ushort Type, uint Value)[]
            { (256, 3, 1), (257, 3, 1), (258, 3, 8), (259, 3, 1), (262, 3, 1), (273, 4, 8), (277, 3, 1), (278, 3, 1), (279, 4, 1) };
        var size = 2 + tags.Length * 12 + 4;
        var data = new byte[10 + size * pages];
        data[0] = data[1] = (byte)'I';
        data[2] = 42;
        data[4] = 10;
        data[8] = 128;
        for (var page = 0; page < pages; page++)
        {
            var ifd = data.AsSpan(10 + size * page, size);
            BinaryPrimitives.WriteUInt16LittleEndian(ifd, (ushort)tags.Length);
            for (var i = 0; i < tags.Length; i++)
            {
                var tag = ifd[(2 + i * 12)..];
                BinaryPrimitives.WriteUInt16LittleEndian(tag, tags[i].Tag);
                BinaryPrimitives.WriteUInt16LittleEndian(tag[2..], tags[i].Type);
                BinaryPrimitives.WriteUInt32LittleEndian(tag[4..], 1);
                BinaryPrimitives.WriteUInt32LittleEndian(tag[8..], tags[i].Value);
            }
            if (page < pages - 1)
                BinaryPrimitives.WriteUInt32LittleEndian(ifd[(size - 4)..], (uint)(10 + size * (page + 1)));
        }
        return data;
    }
}
