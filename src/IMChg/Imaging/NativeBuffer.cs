using System.Runtime.InteropServices;

namespace IMChg.Imaging;

/// <summary>
/// GC の対象にならないメモリ。大きいファイルを続けて扱っても、GC の負担を増やさない
/// </summary>
internal sealed unsafe class NativeBuffer : IDisposable
{
    private readonly bool _fromRsImage;

    public byte* Data { get; private set; }
    public int Length { get; }
    public Span<byte> Span => new(Data, Length);

    public NativeBuffer(long length)
    {
        if (length > Array.MaxLength)
            throw new IOException("2GB 以上のファイルには対応していません。");
        Length = (int)length;
        Data = (byte*)NativeMemory.Alloc((nuint)Math.Max(1, length));
    }

    /// <summary>rsimage が確保したメモリを受け取る</summary>
    public NativeBuffer(RsImage.RSIEncodedData data)
    {
        _fromRsImage = true;
        Data = data.data;
        Length = checked((int)data.size);
    }

    public void Dispose()
    {
        if (Data == null)
            return;
        if (_fromRsImage)
            RsImage.rsimage_free(Data);
        else
            NativeMemory.Free(Data);
        Data = null;
    }

    public static NativeBuffer ReadFile(string path)
    {
        using var handle = File.OpenHandle(path, options: FileOptions.SequentialScan);
        var buffer = new NativeBuffer(RandomAccess.GetLength(handle));
        try
        {
            var offset = 0;
            while (offset < buffer.Length)
            {
                var read = RandomAccess.Read(handle, buffer.Span[offset..], offset);
                if (read == 0)
                    throw new EndOfStreamException("ファイルを最後まで読み取れませんでした。");
                offset += read;
            }
            return buffer;
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }
}
