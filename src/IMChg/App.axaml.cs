using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using IMChg.Config;
using IMChg.Views;

namespace IMChg;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow(AppConfig.Shared.Load().Normalize(), desktop.Args ?? [], AppConfig.Shared.Save);

        base.OnFrameworkInitializationCompleted();
    }
}
