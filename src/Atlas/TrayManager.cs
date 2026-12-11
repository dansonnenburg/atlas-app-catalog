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
/// The close button follows <see cref="AppCatalogSettings.CloseButton"/>: ask (the default), hide to
/// the tray, or exit. Avalonia shuts the app down when the last window closes, so for Ask and Tray the
/// lifetime is switched to explicit shutdown; with Exit it closes on the last window as before. Only
/// a close the user starts is intercepted - Windows signing out or shutting down, the tray's Exit and
/// any programmatic close go straight through, so Atlas never blocks a logoff with a question.</summary>
public sealed class TrayManager : IDisposable
{
    private readonly Window _window;
    private AppCatalogSettings _settings;
    private readonly Func<Task>? _checkNow;
    private bool _attached;
    private bool _startedHidden;
    private TrayIcon? _icon;
    private bool _exiting;
    private bool _asking;
    private readonly Func<Task<CloseChoice?>>? _askOnClose;
    private readonly Action<CloseButtonAction>? _rememberCloseChoice;

    /// <param name="askOnClose">Shows the "minimise or exit?" question; null (no UI, tests) makes
    /// Ask behave like Tray, the choice that loses nothing.</param>
    /// <param name="rememberCloseChoice">Persists a "don't ask again" answer.</param>
    public TrayManager(Window window, AppCatalogSettings settings, Func<Task>? checkNow = null,
                       Func<Task<CloseChoice?>>? askOnClose = null,
                       Action<CloseButtonAction>? rememberCloseChoice = null)
    {
        _window = window;
        _settings = settings;
        _checkNow = checkNow;
        _askOnClose = askOnClose;
        _rememberCloseChoice = rememberCloseChoice;
    }

    /// <summary>True when there should be a tray icon.
    ///
    /// <see cref="AppCatalogSettings.ShowTrayIcon"/> is the user's switch and is on by default, but
    /// the three hide-to-tray behaviours each force an icon regardless: with close-to-tray on and
    /// no icon, closing the window would hide an app with nothing left to click - a lost app, and
    /// no way to quit it but Task Manager.</summary>
    public bool Enabled => _startedHidden
                           || _settings.ShowTrayIcon
                           || _settings.MinimizeToTray
                           || _settings.CloseButton != CloseButtonAction.Exit
                           || _settings.StartMinimized;

    /// <param name="startHidden">Start in the tray (a logon start, or "start hidden"). Forces the icon
    /// for this run whatever the settings say - a hidden window with no icon would be unreachable.</param>
    public void Attach(bool startHidden = false)
    {
        _startedHidden = startHidden;
        // The window hooks go on whether or not there is an icon right now, because Update can turn
        // one on later and the handlers read the settings live.
        _window.Closing += OnClosing;
        _window.PropertyChanged += OnWindowPropertyChanged;
        _attached = true;

        SyncIcon();
        SyncShutdownMode();

        if (startHidden) Hide();
    }

    /// <summary>Take a freshly saved settings object, so a tray change applies on Save instead of
    /// at the next start. The manager used to hold the object loaded at startup while
    /// <c>SettingsViewModel.Save</c> wrote a different one, which is why there was a "restart to
    /// see this change" notice to delete.</summary>
    public void Update(AppCatalogSettings settings)
    {
        _settings = settings;
        if (!_attached) return;
        SyncIcon();
        SyncShutdownMode();
    }

    /// <summary>Create or tear down the icon to match <see cref="Enabled"/>. Idempotent, so Update
    /// can call it on every save.</summary>
    private void SyncIcon()
    {
        if (!Enabled)
        {
            DisposeIcon();
            return;
        }
        if (_icon is not null) return;

        try
        {
            _icon = new TrayIcon
            {
                Icon = LoadIcon(),
                ToolTipText = "Atlas App Catalog",
                IsVisible = true,
                Menu = BuildMenu(),
            };
            _icon.Clicked += (_, _) => Show();
        }
        catch (Exception ex)
        {
            // A desktop with no notification area at all, or a headless test host. Losing the icon
            // is not worth losing the app, and the window still behaves normally without one.
            _icon = null;
            AtlasLog.Warn($"Could not create the tray icon: {ex.Message}");
        }
    }

    /// <summary>Hiding on close needs explicit shutdown, or hiding the only window ends the process,
    /// tray icon and all. Switched back when the close button is set to Exit, so a close means close
    /// again without a restart.</summary>
    private void SyncShutdownMode()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        desktop.ShutdownMode = _settings.CloseButton != CloseButtonAction.Exit
            ? ShutdownMode.OnExplicitShutdown
            : ShutdownMode.OnLastWindowClose;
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
        switch (DecideClose(_settings.CloseButton, _exiting, e.CloseReason, e.IsProgrammatic))
        {
            case CloseOutcome.Close:
                return;
            case CloseOutcome.Hide:
                e.Cancel = true;
                Hide();
                return;
            case CloseOutcome.Ask:
                e.Cancel = true;
                if (_askOnClose is null) { Hide(); return; }
                if (!_asking) _ = AskAsync();
                return;
        }
    }

    public enum CloseOutcome { Close, Hide, Ask }

    /// <summary>What a close does. Pure. Anything but the user's own close (the X, Alt+F4, the
    /// taskbar's Close window) goes through untouched: a prompt during sign-out would hold up
    /// Windows, and the tray's Exit and app shutdown are already the user's answer.</summary>
    internal static CloseOutcome DecideClose(CloseButtonAction action, bool exiting,
                                             WindowCloseReason reason, bool programmatic)
    {
        if (exiting || programmatic || reason != WindowCloseReason.WindowClosing) return CloseOutcome.Close;
        return action switch
        {
            CloseButtonAction.Tray => CloseOutcome.Hide,
            CloseButtonAction.Ask => CloseOutcome.Ask,
            _ => CloseOutcome.Close,
        };
    }

    private async Task AskAsync()
    {
        _asking = true;
        try { ApplyCloseChoice(await _askOnClose!()); }
        catch (Exception ex)
        {
            // A dialog that failed to show must not leave a window that cannot be closed.
            AtlasLog.Warn($"Could not ask how to close: {ex.Message}");
            Hide();
        }
        finally { _asking = false; }
    }

    /// <summary>Acts on the answer: null is Cancel (stay open). "Don't ask again" is saved first, so
    /// the setting is right even when the choice is to exit.</summary>
    internal void ApplyCloseChoice(CloseChoice? choice)
    {
        if (choice is null) return;
        if (choice.Remember) _rememberCloseChoice?.Invoke(choice.Action);
        if (choice.Action == CloseButtonAction.Exit) Exit();
        else Hide();
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Window.WindowStateProperty) return;
        if (!_settings.MinimizeToTray) return;
        if (e.NewValue is WindowState.Minimized) Hide();
    }

    public void Dispose()
    {
        if (_attached)
        {
            _window.Closing -= OnClosing;
            _window.PropertyChanged -= OnWindowPropertyChanged;
            _attached = false;
        }
        DisposeIcon();
    }

    private void DisposeIcon()
    {
        if (_icon is null) return;
        _icon.IsVisible = false;
        _icon.Dispose();
        _icon = null;
    }
}
