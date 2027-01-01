using Avalonia;
using Avalonia.Controls;

namespace IMChg.Config;

/// <summary>
/// ウィンドウの位置（画面のピクセル）と大きさ（論理座標）
/// </summary>
public class WindowInfo
{
    public int? Left { get; set; }
    public int? Top { get; set; }
    public double Width { get; set; } = 900;
    public double Height { get; set; } = 680;
    public bool IsMaximized { get; set; }

    /// <summary>通常の表示のときの位置と大きさを記録する。最大化と最小化の間は、その前の値を残す</summary>
    public void Update(Window window)
    {
        if (window.WindowState == WindowState.Normal)
        {
            (Left, Top) = (window.Position.X, window.Position.Y);
            (Width, Height) = (window.ClientSize.Width, window.ClientSize.Height);
        }
        if (window.WindowState != WindowState.Minimized)
            IsMaximized = window.WindowState == WindowState.Maximized;
    }

    /// <summary>ウィンドウを表示する前に呼び出す</summary>
    public void Restore(Window window)
    {
        window.Width = Math.Max(window.MinWidth, double.IsFinite(Width) ? Width : 900);
        window.Height = Math.Max(window.MinHeight, double.IsFinite(Height) ? Height : 680);

        // モニターを外したときなどに、画面の外に出ないようにする
        if (Left is { } left && Top is { } top &&
            window.Screens.All.Any(x => x.WorkingArea.Contains(new PixelPoint(left + 100, top + 20))))
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = new PixelPoint(left, top);
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        if (IsMaximized)
            window.WindowState = WindowState.Maximized;
    }
}
