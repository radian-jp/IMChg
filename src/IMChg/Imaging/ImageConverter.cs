using IMChg.Conversion;
using System.Numerics;
using System.Runtime.InteropServices;
using static IMChg.Imaging.RsImage;

namespace IMChg.Imaging;

/// <param name="Data">変換後のファイルの内容。<see cref="ItemStatus.Converted"/> の場合だけある</param>
internal sealed record ConvertOutcome(ItemStatus Status, string Message = "", NativeBuffer? Data = null) : IDisposable
{
    public void Dispose() => Data?.Dispose();
}

internal sealed record ConvertOptions(bool SkipTransparent, bool SkipMultiFrame, bool SkipIfNotSmaller);

/// <summary>
/// メモリ上の画像ファイルを、ルールに従って変換する。複数のスレッドから同時に使える
/// </summary>
internal sealed unsafe class ImageConverter(ConvertOptions options, MemoryGate gate)
{
    /// <param name="compareSize">「サイズが減らない」を判定するための、元のサイズ</param>
    public ConvertOutcome Convert(NativeBuffer input, ConversionRule rule, long compareSize, CancellationToken token)
    {
        if (input.Length == 0)
            return new(ItemStatus.Failed, "ファイルが空です");

        var traits = ImageInspector.Inspect(input.Span);
        if (traits.Format == rule.Output && rule.Input != rule.Output)
            return new(ItemStatus.Skipped, $"中身がすでに {rule.Output.ToString().ToUpperInvariant()} です");

        var (pages, pixels) = GetSize(input);
        if (options.SkipMultiFrame && (traits.IsAnimated || pages > 1))
            return new(ItemStatus.Skipped, pages > 1 ? $"複数ページの画像です（{pages} ページ）" : "アニメーションです");

        // 展開した画素と、圧縮のための複製の分
        var memory = pixels * 8;
        gate.Enter(memory, token);
        try
        {
            var outcome = Convert(input, rule, traits);
            if (options.SkipIfNotSmaller && outcome.Data is { } data && data.Length >= compareSize)
            {
                var size = data.Length;
                outcome.Dispose();
                return new(ItemStatus.NotSmaller, $"変換後は {size:#,0} バイトで、小さくなりません");
            }
            return outcome;
        }
        finally
        {
            gate.Exit(memory);
        }
    }

    private ConvertOutcome Convert(NativeBuffer input, ConversionRule rule, ImageTraits traits)
    {
        var encode = CreateOptions(rule);
        RSIEncodedData encoded = default;
        RSIResult result;

        // 透過を残せない形式にするときだけ、画素を調べる
        if (options.SkipTransparent && rule.Output == ImageFormat.Jpeg && traits.MayHaveAlpha)
        {
            RSIDecodedImage image = default;
            result = rsimage_generic_decode_memory(input.Data, (uint)input.Length, 0, null, &image);
            if (result != RSIResult.Ok)
                return new(ItemStatus.Failed, GetMessage(result));
            try
            {
                if (HasTransparentPixel(image.image_data, image.size))
                    return new(ItemStatus.Skipped, "透過があります");

                // ICC プロファイルがなければ、展開した画素をそのまま圧縮して、二重の展開を避ける
                if (!traits.MayHaveIcc)
                {
                    var pixels = new RSIPixels { data = image.image_data, size = image.size, width = image.width, height = image.height };
                    return CreateOutcome(rsimage_encode_memory(&pixels, &encode, null, &encoded), encoded);
                }
            }
            finally
            {
                rsimage_free(image.image_data);
            }
        }

        result = rsimage_convert_memory(input.Data, (nuint)input.Length, 0, 0, 0, &encode, null, &encoded);
        return CreateOutcome(result, encoded);
    }

    /// <summary>PDF の 1 ページを描いて、画像にする</summary>
    public ConvertOutcome ConvertPage(PdfDocument document, int index, int dpi, ConversionRule rule, CancellationToken token)
    {
        var (width, height) = document.GetPageSize(index, dpi);
        var memory = (long)width * height * 8;
        gate.Enter(memory, token);
        try
        {
            var result = document.Render(index, width, height, out var image);
            if (result != RSIResult.Ok)
                return new(ItemStatus.Failed, GetMessage(result));
            try
            {
                var encode = CreateOptions(rule);
                var pixels = new RSIPixels { data = image.image_data, size = image.size, width = image.width, height = image.height };
                RSIEncodedData encoded = default;
                return CreateOutcome(rsimage_encode_memory(&pixels, &encode, null, &encoded), encoded);
            }
            finally
            {
                rsimage_free(image.image_data);
            }
        }
        finally
        {
            gate.Exit(memory);
        }
    }

    private static RSIEncodeOptions CreateOptions(ConversionRule rule) => new()
    {
        struct_size = (uint)sizeof(RSIEncodeOptions),
        format = (int)rule.Output,
        quality = rule.Quality,
        effort = rule.Effort,
        lossless = rule.IsLossless ? 1 : 0
    };

    private static ConvertOutcome CreateOutcome(RSIResult result, RSIEncodedData data)
        => result == RSIResult.Ok
            ? new(ItemStatus.Converted, "", new NativeBuffer(data))
            : new(ItemStatus.Failed, GetMessage(result));

    private static bool HasTransparentPixel(byte* data, nuint size)
    {
        const int Block = 1 << 20;
        for (nuint offset = 0; offset < size; offset += Block)
        {
            var pixels = new ReadOnlySpan<uint>(data + offset, (int)(Math.Min(size - offset, Block) / 4));
            if (!IsOpaque(pixels))
                return true;
        }
        return false;
    }

    /// <summary>すべての画素のアルファ（最上位のバイト）が 255 かどうか</summary>
    private static bool IsOpaque(ReadOnlySpan<uint> pixels)
    {
        var vectors = MemoryMarshal.Cast<uint, Vector<uint>>(pixels);
        var all = Vector<uint>.AllBitsSet;
        foreach (var vector in vectors)
            all &= vector;
        var alpha = uint.MaxValue;
        for (var i = 0; i < Vector<uint>.Count; i++)
            alpha &= all[i];
        foreach (var pixel in pixels[(vectors.Length * Vector<uint>.Count)..])
            alpha &= pixel;
        return alpha >> 24 == 255;
    }

    /// <summary>ページ数と画素数。調べられない場合は 0（理由は、変換したときに分かる）</summary>
    private static (uint Pages, long Pixels) GetSize(NativeBuffer input)
    {
        void* document;
        RSIDocumentInfo info;
        if (rsimage_document_open(input.Data, (nuint)input.Length, &document, &info) != RSIResult.Ok)
            return default;
        try
        {
            RSIPageInfo page;
            return rsimage_document_page_info(document, 0, &page) == RSIResult.Ok
                ? (info.page_count, (long)page.width * (long)page.height)
                : (info.page_count, 0);
        }
        finally
        {
            rsimage_document_close(document);
        }
    }

    private static string GetMessage(RSIResult result) => result switch
    {
        RSIResult.HeaderParseFailure => "画像の構造を読み取れません（壊れている可能性があります）",
        RSIResult.FrameDecodeFailure => "画像を展開できません（壊れている可能性があります）",
        RSIResult.AllocationFailure => "画像が大きすぎるか、メモリが足りません",
        RSIResult.UnsupportedFormat => "対応していない形式です",
        RSIResult.EncodeFailure => "画像を圧縮できません",
        RSIResult.UnsupportedOutput => "出力の設定に対応していません",
        _ => $"変換できません（{result}）"
    };
}
