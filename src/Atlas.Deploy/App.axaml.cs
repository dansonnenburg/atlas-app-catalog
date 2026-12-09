using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Atlas.Deploy;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Modal close-apps/restart dialogs come and go; don't let that exit the app.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var vm = new DeployViewModel(Program.Spec);
            var window = new ProgressWindow { DataContext = vm };
            desktop.MainWindow = window;

            window.Opened += async (_, _) =>
            {
                var result = await vm.RunAsync(window);
                Program.ExitCode = result.ExitCode;
                // Hard-exit so the process ALWAYS terminates with this code - a lingering window/timer
                // must never keep it alive, or the launching App Catalog's wait hangs and its buttons
                // stay disabled. This is a transient tool, so an abrupt exit at the very end is fine.
                Environment.Exit(result.ExitCode);
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
