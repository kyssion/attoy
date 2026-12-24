using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.App.Views;

namespace Attoy.App;

public partial class App : Application
{
    private WindowManager? _windowManager;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var services = AppServices.OpenDefault();
            var launch = AppLaunchOptions.Parse(desktop.Args ?? []);
            _windowManager = new WindowManager(services, desktop);
            SingleInstanceRuntime.SetHandler(args =>
                Dispatcher.UIThread.Post(() => _windowManager?.HandleExternalArgs(args)));
            _windowManager.OpenInitial(launch);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
