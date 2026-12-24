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
            var launch = AppLaunchOptions.Parse(desktop.Args ?? []);
            var viewModel = new MainWindowViewModel(services, launch);
            var window = new MainWindow
            {
                DataContext = viewModel,
            };
            viewModel.AttachWindow(window);
            desktop.MainWindow = window;
            desktop.ShutdownRequested += (_, _) =>
            {
                viewModel.Dispose();
                services.Dispose();
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
