using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace Atlas;

public partial class App : Application
{
    private SingleInstance? _instance;
    private TrayManager? _tray;
    private ShowSignal? _show;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // One window at a time. A second launch (a Start Menu click, a toast click while the app
            // is already up) asks the running Atlas to show its window, then exits rather than
            // opening a rival queue.
            _instance = SingleInstance.Claim();
            if (!_instance.Acquired)
            {
                ShowSignal.Request();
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

            var startHidden = StartsHidden(desktop.Args, settings);

            var viewModel = new AppCatalogViewModel();
            var window = new MainWindow { DataContext = viewModel };

            // A hidden start must not hand the window to the lifetime: the lifetime shows its
            // MainWindow after this method returns, which undid any Hide() done here (the reason
            // "Start hidden in the tray" never actually started hidden). The tray shows it later.
            if (!startHidden) desktop.MainWindow = window;

            _tray = new TrayManager(window, settings,
                                    () => viewModel.CheckNowCommand.ExecuteAsync(null));
            _tray.Attach(startHidden);

            _show = new ShowSignal(() => Dispatcher.UIThread.Post(() => _tray?.Show()));

            var startup = new StartupRegistration();
            startup.Apply(settings.StartWithWindows);

            // So a tray change on Save takes effect now rather than at the next start - the manager
            // is otherwise left holding the settings object loaded above.
            viewModel.SettingsApplied += s =>
            {
                _tray?.Update(s);
                startup.Apply(s.StartWithWindows);
            };

            desktop.Exit += (_, _) =>
            {
                _show?.Dispose();
                _tray?.Dispose();
                _instance?.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Start in the tray rather than on screen: launched at logon (<c>--startup</c>), or the
    /// user asked for it. Pure.</summary>
    internal static bool StartsHidden(string[]? args, AppCatalogSettings settings) =>
        settings.StartMinimized ||
        (args ?? Array.Empty<string>()).Any(a => string.Equals(a, AtlasConstants.StartupArg, StringComparison.OrdinalIgnoreCase));
}
