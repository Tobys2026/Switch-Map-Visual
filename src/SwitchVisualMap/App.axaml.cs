using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using System.Linq;
using SwitchVisualMap.Services;
using SwitchVisualMap.ViewModels;
using SwitchVisualMap.Views;

namespace SwitchVisualMap;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        UiDispatcher.CheckAccess = () => Dispatcher.UIThread.CheckAccess();
        UiDispatcher.Post = a => Dispatcher.UIThread.Post(a);
        UiDispatcher.Invoke = a => Dispatcher.UIThread.Invoke(a);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            bool demo = desktop.Args?.Contains("--demo") == true;
            var vm = new MainViewModel(new AvaloniaFileDialogService(window), demo ? new DemoSwitchConnection() : null);
            window.DataContext = vm;
            desktop.MainWindow = window;

            // Demo mode skips the vendor prompt; picking a profile auto-connects to the fake console.
            if (demo)
                vm.SelectProfileCommand.Execute(Services.SwitchProfiles.Cisco);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
