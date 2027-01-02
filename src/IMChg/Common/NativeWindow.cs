using Avalonia.Controls;
using System.Runtime.InteropServices;

namespace IMChg.Common;

/// <summary>起動中のウィンドウを前に出すための、Windows の機能</summary>
internal static partial class NativeWindow
{
    private const int SW_RESTORE = 9;
    private const uint ASFW_ANY = uint.MaxValue;

    /// <summary>このアプリの代わりに、起動中の IMChg が前に出られるようにする。起動時に呼び出す</summary>
    public static void AllowOthersToActivate() => AllowSetForegroundWindow(ASFW_ANY);

    /// <summary>ウィンドウを前に出す。最小化されている場合は、その前の状態（最大化を含む）に戻す</summary>
    public static void BringToFront(Window window)
    {
        if (window.WindowState == WindowState.Minimized && window.TryGetPlatformHandle() is { } handle)
            ShowWindow(handle.Handle, SW_RESTORE);
        window.Activate();
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint window, int command);
}
