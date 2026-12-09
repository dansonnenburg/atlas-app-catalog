using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;

namespace Atlas;

/// <summary>The tray icon, and the minimise/close-to-tray behaviour around it.
///
/// Avalonia's <see cref="TrayIcon"/> is cross-platform, so unlike the toast code this needs no
/// Windows guard - on a desktop with no system tray it simply does not appear.
///
/// Close-to-tray needs care: Avalonia shuts the app down when the last window closes, so with the
/// setting on the lifetime is switched to explicit shutdown and "Exit" becomes the only way out.
/// That switch happens only when the setting is on, so the default behaviour - close means close -
/// is unchanged and there is no window that refuses to die.</summary>
public sealed class TrayManager : IDisposable
{
    private readonly Window _window;
    private readonly AppCatalogSettings _settings;
    private readonly Func<Task>? _checkNow;
    private TrayIcon? _icon;
    private bool _exiting;

    public TrayManager(Window window, AppCatalogSettings settings, Func<Task>? checkNow = null)
    {
        _window = window;
        _settings = settings;
        _checkNow = checkNow;
    }

    /// <summary>True when either tray behaviour is switched on; nothing is created otherwise, so a
    /// user who wants no tray icon gets no tray icon.</summary>
    public bool Enabled => _settings.MinimizeToTray || _settings.CloseToTray || _settings.StartMinimized;

    public void Attach()
    {
        if (!Enabled) return;

        _icon = new TrayIcon
        {
            Icon = LoadIcon(),
            ToolTipText = "Atlas App Catalog",
            IsVisible = true,
            Menu = BuildMenu(),
        };
        _icon.Clicked += (_, _) => Show();

        if (_settings.CloseToTray && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Otherwise hiding the only window would end the process, tray icon and all.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }

        _window.Closing += OnClosing;
        _window.PropertyChanged += OnWindowPropertyChanged;

        if (_settings.StartMinimized) Hide();
    }

    private NativeMenu BuildMenu()
    {
        var open = new NativeMenuItem("Open Atlas");
        open.Click += (_, _) => Show();

        var check = new NativeMenuItem("Check for updates now");
        check.Click += async (_, _) =>
        {
            Show();
            if (_checkNow is not null) await _checkNow();
        };

        var exit = new NativeMenuItem("Exit");
        exit.Click += (_, _) => Exit();

        return new NativeMenu { Items = { open, check, new NativeMenuItemSeparator(), exit } };
    }

    /// <summary>The app icon, or <c>null</c> if it cannot be read - a tray icon with no picture is
    /// still better than a crash on startup.</summary>
    private static WindowIcon? LoadIcon()
    {
        try
        {
            return new WindowIcon(AssetLoader.Open(new Uri("avares://Atlas/Assets/app.ico")));
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void Show()
    {
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private void Hide() => _window.Hide();

    private void Exit()
    {
        _exiting = true;
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
        else
            _window.Close();
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_exiting || !_settings.CloseToTray) return;
        e.Cancel = true;
        Hide();
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Window.WindowStateProperty) return;
        if (!_settings.MinimizeToTray) return;
        if (e.NewValue is WindowState.Minimized) Hide();
    }

    public void Dispose()
    {
        _window.Closing -= OnClosing;
        _window.PropertyChanged -= OnWindowPropertyChanged;
        if (_icon is null) return;
        _icon.IsVisible = false;
        _icon.Dispose();
        _icon = null;
    }
}
