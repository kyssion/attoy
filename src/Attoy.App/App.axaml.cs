using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.App.Views;

namespace Attoy.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var services = AppServices.OpenDefault();
            desktop.MainWindow = new MainWindow
            {
                DataContext = new MainWindowViewModel(services),
            };
            desktop.ShutdownRequested += (_, _) => services.Dispose();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
