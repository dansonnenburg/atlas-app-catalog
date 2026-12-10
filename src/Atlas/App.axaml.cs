using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Atlas;

public partial class App : Application
{
    private SingleInstance? _instance;
    private TrayManager? _tray;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // One window at a time. A second launch (a stray shortcut, a toast click while the app
            // is already up) exits immediately rather than opening a rival queue.
            _instance = SingleInstance.Claim();
            if (!_instance.Acquired)
            {
                _instance.Dispose();
                desktop.Shutdown();
                base.OnFrameworkInitializationCompleted();
                return;
            }

            // LoadMigrated seeds any app the catalog ships held (LightBurn) into this machine's
            // settings. settings.json is never written on first run, so a new Pins list would
            // otherwise start empty on every existing install and the default would reach nobody.
            var settings = PinMigration.LoadMigrated(new AppCatalogSettingsStore());
            AtlasLog.Configure(settings.LogPath, settings.LogLevel);
            AtlasLog.Info("Atlas started.");

            var viewModel = new AppCatalogViewModel();
            var window = new MainWindow { DataContext = viewModel };
            desktop.MainWindow = window;

            _tray = new TrayManager(window, settings,
                                    () => viewModel.CheckNowCommand.ExecuteAsync(null));
            _tray.Attach();

            // So a tray change on Save takes effect now rather than at the next start - the manager
            // is otherwise left holding the settings object loaded above.
            viewModel.SettingsApplied += s => _tray?.Update(s);

            desktop.Exit += (_, _) =>
            {
                _tray?.Dispose();
                _instance?.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
