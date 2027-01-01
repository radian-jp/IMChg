using static IMChg.Imaging.RsImage;

namespace IMChg.Imaging;

/// <summary>
/// メモリに読み込んだ PDF。ページは、複数のスレッドから同時に描画できる
/// </summary>
internal sealed unsafe class PdfDocument : IDisposable
{
    /// <summary>200 dpi のときの、長辺の上限（ピクセル）。ポスターのような大きいページが、巨大な画像にならないようにする。IMV と同じ値</summary>
    private const double MaxPixels = 6000;

    /// <summary>描画できる画素数。rsimage の上限（512MB）より、端数の分だけ小さくする</summary>
    private const double MaxRenderPixels = 512.0 * 1024 * 1024 / 4 * 0.999;

    private readonly NativeBuffer _data;
    private void* _document;

    public int PageCount { get; }

    private PdfDocument(NativeBuffer data)
    {
        _data = data;
        void* document;
        RSIDocumentInfo info;
        var result = rsimage_document_open(data.Data, (nuint)data.Length, &document, &info);
        if (result == RSIResult.PasswordRequired)
            throw new NotSupportedException("パスワード付きの PDF には対応していません");
        if (result != RSIResult.Ok)
            throw new InvalidDataException(result.ToString());
        _document = document;
        PageCount = (int)info.page_count;
        if (info.format != (int)RSIDocumentFormat.Pdf || PageCount == 0)
        {
            rsimage_document_close(document);
            throw new InvalidDataException(PageCount == 0 ? "ページがありません" : "中身が PDF ではありません");
        }
    }

    public static PdfDocument Open(string path)
    {
        var data = NativeBuffer.ReadFile(path);
        try
        {
            return new(data);
        }
        catch
        {
            data.Dispose();
            throw;
        }
    }

    /// <summary>指定した解像度で描くときの、ページの大きさ（ピクセル）</summary>
    public (uint Width, uint Height) GetPageSize(int index, int dpi)
    {
        RSIPageInfo page;
        var result = rsimage_document_page_info(_document, (uint)index, &page);
        if (result != RSIResult.Ok || !(page.width > 0 && page.height > 0))
            throw new InvalidDataException("ページの大きさを読み取れません");
        var scale = Math.Min(dpi / 72.0, MaxPixels * dpi / 200 / Math.Max(page.width, page.height));
        scale = Math.Min(scale, Math.Sqrt(MaxRenderPixels / ((double)page.width * page.height)));
        return ((uint)Math.Max(1, Math.Round(page.width * scale)), (uint)Math.Max(1, Math.Round(page.height * scale)));
    }

    /// <summary>白い背景に描画する。<paramref name="image"/> は、使い終わったら rsimage_free で解放する</summary>
    public RSIResult Render(int index, uint width, uint height, out RSIDecodedImage image)
    {
        image = default;
        fixed (RSIDecodedImage* output = &image)
            return rsimage_document_decode_page(_document, (uint)index, width, height, 0, 0, null, output);
    }

    /// <summary>描画がすべて終わってから呼び出す</summary>
    public void Dispose()
    {
        if (_document == null)
            return;
        rsimage_document_close(_document);
        _document = null;
        _data.Dispose();
    }
}
