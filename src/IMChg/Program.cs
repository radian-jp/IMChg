using Avalonia;
using IMChg.Common;
using IMChg.Config;

namespace IMChg;

internal static class Program
{
    /// <summary>後から起動した IMChg に渡されたファイルの受け付け。使えない場合は null</summary>
    public static OpenRequestChannel? OpenRequests { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        InitializeLog();

        // 起動中の IMChg に渡す場合は、そのウィンドウを前に出せるようにする
        string[] paths = [.. args.Select(GetFullPath)];
        if (paths.Length > 0)
            NativeWindow.AllowOthersToActivate();
        if (OpenRequestChannel.SendOrListen(paths, out var channel))
            return;

        OpenRequests = channel;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(paths);
    }

    /// <summary>起動中の IMChg とは現在のフォルダが違うことがあるため、完全なパスにする</summary>
    private static string GetFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return path;
        }
    }

    /// <summary>
    /// エラーをファイルに記録する。アプリが終了してしまうエラーも、終了する前に記録する。
    /// </summary>
    private static void InitializeLog()
    {
        Logger.Shared.FilePath = AppConfig.LogPath;

        var version = typeof(Program).Assembly.GetName().Version?.ToString(3);
        AppDomain.CurrentDomain.UnhandledException += (_, e)
            => Logger.Shared.Error($"予期しないエラーのため終了します。（IMChg {version}、{Environment.OSVersion}）\n{e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => Logger.Shared.Error(e.Exception.ToString());
    }

    // XAML プレビューアーからも参照される
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
