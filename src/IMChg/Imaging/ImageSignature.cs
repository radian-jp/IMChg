using System.IO.Hashing;
using static IMChg.Imaging.RsImage;

namespace IMChg.Imaging;

/// <summary>
/// 同じ画像かどうかを、おおまかに比べるための特徴。圧縮の方法が違い、画素が一致しないものも比べられる
/// </summary>
/// <remarks>
/// 画像を小さなマスに分け、マスごとの平均の色を比べる。JPEG などの圧縮による誤差は、マスの中でほぼ打ち消し合うが、
/// 絵の違いは残る。マスに比べてとても小さな違いは、見分けられない。
/// 縮小して展開すると、縮小の方法が形式によって違い、圧縮の誤差より大きな差ができるため、元の大きさで展開する
/// </remarks>
internal sealed unsafe class ImageSignature
{
    /// <summary>長いほうの辺を分けるマスの数の上限</summary>
    private const int MaxCells = 128;

    /// <summary>マスの幅と高さの下限。JPEG が圧縮する単位と同じ</summary>
    private const int MinCellSize = 8;

    /// <summary>
    /// 同じ画像とみなす差の上限（0～255）。明るさはマスごと、色は 2×2 マスごと、平均は全体で比べる。
    /// 写真やイラストは、品質 30 の JPEG でもこの範囲に収まる。鮮やかな色の細い線だけの画像は、品質 75 で超えることがある
    /// </summary>
    private const double MaxLumaDifference = 9, MaxColorDifference = 12, MaxMeanDifference = 4;

    /// <summary>
    /// 平均に対する、最大の差の倍率の上限。圧縮の誤差は全体に広がる（10 倍ほどまで）が、絵の違いは一部に集中する（ほとんどは 20 倍以上）。
    /// 差がごく小さい場合は調べない
    /// </summary>
    private const double MaxConcentration = 15, IgnoredDifference = 3;

    private readonly UInt128 _hash;
    private readonly int _width, _height, _columns, _rows;

    /// <summary>マスごとの、赤、緑、青の平均。画像として読み取れない場合は null</summary>
    private readonly float[]? _cells;

    /// <param name="gate">同時に展開する量を制限する</param>
    public ImageSignature(NativeBuffer input, MemoryGate gate, CancellationToken token)
    {
        _hash = XxHash128.HashToUInt128(input.Span);
        void* document = null;
        RSIDocumentInfo info;
        if (input.Length == 0 || rsimage_document_open(input.Data, (nuint)input.Length, &document, &info) != RSIResult.Ok)
            return;
        try
        {
            RSIPageInfo page;
            if (info.page_count == 0 || rsimage_document_page_info(document, 0, &page) != RSIResult.Ok)
                return;

            var memory = (long)((double)page.width * page.height * 4);
            gate.Enter(memory, token);
            RSIDecodedImage image = default;
            try
            {
                if (rsimage_document_decode_page(document, 0, 0, 0, 0, 0, null, &image) != RSIResult.Ok)
                    return;
                (_width, _height) = ((int)image.width, (int)image.height);
                var size = Math.Max(MinCellSize, (Math.Max(_width, _height) + MaxCells - 1) / MaxCells);
                _columns = (_width + size - 1) / size;
                _rows = (_height + size - 1) / size;
                _cells = GetCells(image.image_data, size);
            }
            finally
            {
                if (image.image_data != null)
                    rsimage_free(image.image_data);
                gate.Exit(memory);
            }
        }
        finally
        {
            rsimage_document_close(document);
        }
    }

    /// <summary>マスごとの平均を求める。透けている部分は、JPEG に変換するときと同じく、白に重ねる</summary>
    private float[] GetCells(byte* pixel, int size)
    {
        var cells = new float[_columns * _rows * 3];
        var line = pixel;
        var pitch = (nint)_width * 4;
        for (var row = 0; row < _rows; row++)
        {
            var height = Math.Min(size, _height - row * size);
            for (var column = 0; column < _columns; column++)
            {
                var width = Math.Min(size, _width - column * size);
                long red = 0, green = 0, blue = 0;
                for (var y = 0; y < height; y++)
                {
                    var p = line + y * pitch + (nint)column * size * 4;
                    for (var end = p + width * 4; p < end; p += 4)
                    {
                        // 後で 255 で割る
                        int alpha = p[3], white = (255 - alpha) * 255;
                        red += p[0] * alpha + white;
                        green += p[1] * alpha + white;
                        blue += p[2] * alpha + white;
                    }
                }
                var scale = 1 / (255.0 * width * height);
                var i = (row * _columns + column) * 3;
                (cells[i], cells[i + 1], cells[i + 2]) = ((float)(red * scale), (float)(green * scale), (float)(blue * scale));
            }
            line += size * pitch;
        }
        return cells;
    }

    /// <summary>同じ画像とみられるかどうか。大きさ（ピクセル）が違うものは、別の画像とする</summary>
    public bool IsSimilar(ImageSignature other)
    {
        if (_hash == other._hash)
            return true;
        if (_width != other._width || _height != other._height)
            return false;
        return Compare(other) is { Luma: <= MaxLumaDifference, Color: <= MaxColorDifference, Mean: <= MaxMeanDifference } x
            && Math.Max(x.Luma, x.Color) <= Math.Max(IgnoredDifference, x.Mean * MaxConcentration);
    }

    /// <returns>マスごとの明るさの差の最大、2×2 マスごとの色の差の最大、全体の差の平均。比べられない場合は null</returns>
    internal (double Luma, double Color, double Mean)? Compare(ImageSignature other)
    {
        if (_cells is not { } a || other._cells is not { } b || _columns != other._columns || _rows != other._rows)
            return null;

        double luma = 0, color = 0, sum = 0;
        for (var y = 0; y < _rows; y++)
        {
            for (var x = 0; x < _columns; x++)
            {
                var i = (y * _columns + x) * 3;
                var (r, g, blue) = (a[i] - b[i], a[i + 1] - b[i + 1], a[i + 2] - b[i + 2]);
                luma = Math.Max(luma, Math.Abs(r * 0.299 + g * 0.587 + blue * 0.114));
                sum += Math.Abs(r) + Math.Abs(g) + Math.Abs(blue);
            }
        }

        // JPEG は、色の解像度を半分にすることが多いため、色は広い範囲で比べる
        for (var y = 0; y < _rows; y += 2)
        {
            for (var x = 0; x < _columns; x += 2)
            {
                var (bottom, right) = (Math.Min(y + 2, _rows), Math.Min(x + 2, _columns));
                for (var channel = 0; channel < 3; channel++)
                {
                    double difference = 0;
                    for (var v = y; v < bottom; v++)
                        for (var u = x; u < right; u++)
                            difference += a[(v * _columns + u) * 3 + channel] - b[(v * _columns + u) * 3 + channel];
                    color = Math.Max(color, Math.Abs(difference) / ((bottom - y) * (right - x)));
                }
            }
        }
        return (luma, color, sum / a.Length);
    }
}
