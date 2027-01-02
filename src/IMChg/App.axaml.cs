using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using IMChg.Config;
using IMChg.Views;

namespace IMChg;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow(AppConfig.Shared.Load().Normalize(), desktop.Args ?? [], AppConfig.Shared.Save);
            desktop.MainWindow = window;
            if (Program.OpenRequests is { } requests)
            {
                window.Opened += (_, _) => requests.Start(paths => Dispatcher.UIThread.Post(() => _ = window.ReceiveAsync(paths)));
                window.Closed += (_, _) => requests.Dispose();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
