using System.Runtime.InteropServices;

namespace IMChg.Common;

/// <summary>
/// ファイルをごみ箱に移す
/// </summary>
internal static unsafe partial class RecycleBin
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SHFILEOPSTRUCTW
    {
        public nint hwnd;
        public uint wFunc;
        public char* pFrom;
        public char* pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public void* hNameMappings;
        public char* lpszProgressTitle;
    }

    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;

    [LibraryImport("shell32.dll")]
    private static partial int SHFileOperationW(SHFILEOPSTRUCTW* operation);

    /// <summary>
    /// まとめて移す。ごみ箱を使えないドライブでは、完全に削除してよいかを Windows が確認する。
    /// 移せたかどうかは、ファイルが残っているかで確かめること。
    /// </summary>
    public static void Send(IReadOnlyCollection<string> paths)
    {
        if (paths.Count == 0)
            return;

        // パスを「\0」で区切り、最後に「\0」をもう 1 つ付ける
        var from = string.Join('\0', paths) + "\0\0";
        var thread = new Thread(() =>
        {
            fixed (char* p = from)
            {
                var operation = new SHFILEOPSTRUCTW
                {
                    wFunc = FO_DELETE,
                    pFrom = p,
                    fFlags = FOF_SILENT | FOF_NOCONFIRMATION | FOF_ALLOWUNDO | FOF_NOERRORUI | FOF_WANTNUKEWARNING
                };
                _ = SHFileOperationW(&operation);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }
}
