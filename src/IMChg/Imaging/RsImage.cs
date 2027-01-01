using System.Runtime.InteropServices;

namespace IMChg.Imaging;

/// <summary>
/// rsimage.dll の宣言。説明は rsimage の README を参照
/// </summary>
internal static unsafe partial class RsImage
{
    public enum RSIResult : int
    {
        Ok = 0,
        InvalidInput = -1,
        HeaderParseFailure = -2,
        FrameDecodeFailure = -3,
        AllocationFailure = -4,
        UnsupportedFormat = -5,
        InternalError = -6,
        PasswordRequired = -7,
        EncodeFailure = -8,
        UnsupportedOutput = -9
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RSIDecodedImage
    {
        public uint width;
        public uint height;
        public nuint size;
        public byte* image_data;
        public void* image_object_handle;
    }

    public enum RSIDocumentFormat : int
    {
        Image = 0,
        Tiff = 1,
        Pdf = 2
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RSIDocumentInfo
    {
        public int format;
        public uint page_count;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RSIPageInfo
    {
        public int kind;
        public float width;
        public float height;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RSIPixels
    {
        public byte* data;
        public nuint size;
        public uint width;
        public uint height;
        public nuint stride;
        public int format;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RSIEncodeOptions
    {
        public uint struct_size;
        public int format;
        public int quality;
        public int effort;
        public int lossless;
        public int subsampling;
        public int compression;
        public uint background;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RSIEncodedData
    {
        public byte* data;
        public nuint size;
    }

    /// <summary>
    /// rsimage の内部で使うスレッド数（AVIF の圧縮など）を制限する。指定しないと、すべての CPU を使う。
    /// 内部のスレッドは最初に使うときに一度だけ作られるため、後から変えた値は、次に起動したときから有効になる
    /// </summary>
    public static void LimitThreads(int threads)
        => Environment.SetEnvironmentVariable("RAYON_NUM_THREADS", threads.ToString());

    [LibraryImport("rsimage.dll")]
    public static partial void rsimage_free(byte* image_data);

    [LibraryImport("rsimage.dll")]
    public static partial RSIResult rsimage_generic_decode_memory(
        byte* image_data, uint image_data_size, int format, void* allocator, RSIDecodedImage* output);

    [LibraryImport("rsimage.dll")]
    public static partial RSIResult rsimage_document_open(byte* data, nuint size, void** document, RSIDocumentInfo* info);

    [LibraryImport("rsimage.dll")]
    public static partial RSIResult rsimage_document_page_info(void* document, uint page_index, RSIPageInfo* info);

    [LibraryImport("rsimage.dll")]
    public static partial RSIResult rsimage_document_decode_page(
        void* document, uint page_index, uint max_width, uint max_height, int filter, int format, void* allocator, RSIDecodedImage* output);

    [LibraryImport("rsimage.dll")]
    public static partial void rsimage_document_close(void* document);

    [LibraryImport("rsimage.dll")]
    public static partial RSIResult rsimage_encode_memory(
        RSIPixels* pixels, RSIEncodeOptions* options, void* allocator, RSIEncodedData* output);

    [LibraryImport("rsimage.dll")]
    public static partial RSIResult rsimage_convert_memory(
        byte* data, nuint size, uint max_width, uint max_height, int filter,
        RSIEncodeOptions* options, void* allocator, RSIEncodedData* output);
}
