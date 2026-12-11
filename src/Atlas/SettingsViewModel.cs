using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Atlas;

/// <summary>One excluded app, as shown in the settings list.</summary>
public sealed record ExclusionRow(string Entry, string AppId, string Version)
{
    public string Label => string.IsNullOrEmpty(Version)
        ? AppId
        : $"{AppId}  (version {Version} only)";
}

/// <summary>The settings surface: everything that was previously either a gear-panel strip or a
/// hard-coded constant.
///
/// The schedule keeps its own view model (it talks to the Windows scheduler and has its own busy
/// state); this one owns the rest - notifications, tray behaviour, the catalog file, the log, and
/// the exclusion list - and saves them as one atomic write to settings.json, so a half-applied
/// settings change is not a state the file can be in.</summary>
public partial class SettingsViewModel : ObservableObject
{
    private readonly AppCatalogSettingsStore _store;
    private readonly AppCatalogViewModel _catalog;

    public SettingsViewModel(AppCatalogViewModel catalog, AppCatalogSettingsStore? store = null)
    {
        _catalog = catalog;
        _store = store ?? new AppCatalogSettingsStore();
        Load();
    }

    /// <summary>The scheduling panel, unchanged - it owns the scheduled-task plumbing.</summary>
    public ScheduleSettingsViewModel Schedule => _catalog.Schedule;

    /// <summary>The owning catalog, exposed so the view can bind navigation commands (the back button)
    /// without reaching up the visual tree for the window's DataContext - which this UserControl does
    /// not have when it is hosted on its own in a test.</summary>
    public AppCatalogViewModel Catalog => _catalog;

    // --- notifications ---------------------------------------------------------------------------

    /// <summary>Hours between "updates available" toasts. 0 means never throttle.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThrottleLabel))]
    private int notifyThrottleHours = 6;

    public string ThrottleLabel => NotifyThrottleHours <= 0
        ? "Every scheduled check that finds updates will notify."
        : $"At most one notification every {NotifyThrottleHours}h.";

    // --- tray ------------------------------------------------------------------------------------

    [ObservableProperty] private bool showTrayIcon;

    /// <summary>Start Atlas at logon, hidden in the tray (a per-user Run entry; no prompt needed).</summary>
    [ObservableProperty] private bool startWithWindows;
    [ObservableProperty] private bool minimizeToTray;
    /// <summary>What the close button does. Bound through <see cref="CloseButtonIndex"/>, whose order
    /// is the enum's: Ask, Tray, Exit.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CloseButtonIndex))]
    private CloseButtonAction closeButton = CloseButtonAction.Ask;

    public IReadOnlyList<string> CloseButtonOptions { get; } =
        new[] { "Ask each time", "Minimize to the tray", "Exit Atlas" };

    public int CloseButtonIndex
    {
        get => (int)CloseButton;
        set { if (Enum.IsDefined(typeof(CloseButtonAction), value)) CloseButton = (CloseButtonAction)value; }
    }

    // --- refresh ---------------------------------------------------------------------------------

    /// <summary>Minutes between automatic re-scans while Atlas runs. 0 = off.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoRefreshLabel))]
    private int autoRefreshMinutes = AppCatalogSettings.DefaultAutoRefreshMinutes;

    public string AutoRefreshLabel => AppCatalogSettings.AutoRefreshInterval(AutoRefreshMinutes) is { } every
        ? $"Re-scans installed apps and updates every {Describe(every)} while Atlas is running."
        : "Automatic refresh is off. Use Refresh in the toolbar.";

    private static string Describe(TimeSpan t) =>
        t.TotalMinutes < 60 ? $"{t.TotalMinutes:0} minutes"
        : t.TotalMinutes % 60 == 0 ? (t.TotalHours == 1 ? "hour" : $"{t.TotalHours:0} hours")
        : $"{t.TotalMinutes:0} minutes";
    [ObservableProperty] private bool startMinimized;

    // --- logging ---------------------------------------------------------------------------------

    public IReadOnlyList<AtlasLogLevel> LogLevels { get; } =
        new[] { AtlasLogLevel.Debug, AtlasLogLevel.Info, AtlasLogLevel.Warn, AtlasLogLevel.Error, AtlasLogLevel.Off };

    [ObservableProperty] private AtlasLogLevel logLevel = AtlasLogLevel.Info;

    [ObservableProperty] private string logPath = "";

    public string EffectiveLogPath => string.IsNullOrWhiteSpace(LogPath) ? AtlasLog.Path : LogPath;

    // --- catalog ---------------------------------------------------------------------------------

    /// <summary>Which catalog is in use and where it came from, straight from the catalog itself.</summary>
    public string CatalogSummary => AppCatalogViewModel.DescribeCatalog();

    // --- exclusions ------------------------------------------------------------------------------

    public ObservableCollection<ExclusionRow> Exclusions { get; } = new();

    /// <summary>The id to exclude, optionally <c>id@version</c> to skip just one release.</summary>
    [ObservableProperty] private string newExclusion = "";

    [ObservableProperty] private string statusMessage = "";

    private void Load()
    {
        var s = _store.Load();
        NotifyThrottleHours = s.NotifyThrottleHours;
        ShowTrayIcon = s.ShowTrayIcon;
        StartWithWindows = s.StartWithWindows;
        MinimizeToTray = s.MinimizeToTray;
        CloseButton = s.CloseButton;
        AutoRefreshMinutes = s.AutoRefreshMinutes;
        StartMinimized = s.StartMinimized;
        LogLevel = s.LogLevel;
        LogPath = s.LogPath;
        Exclusions.Clear();
        foreach (var row in ToRows(s.Exclusions)) Exclusions.Add(row);
    }

    /// <summary>Pure projection of stored entries to display rows, so the id/version split is
    /// testable. Blank and duplicate entries are dropped.</summary>
    internal static IReadOnlyList<ExclusionRow> ToRows(IEnumerable<string> entries)
    {
        var rows = new List<ExclusionRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in entries)
        {
            var entry = (raw ?? "").Trim();
            if (entry.Length == 0 || !seen.Add(entry)) continue;

            var at = entry.LastIndexOf('@');
            rows.Add(at > 0
                ? new ExclusionRow(entry, entry[..at].Trim(), entry[(at + 1)..].Trim())
                : new ExclusionRow(entry, entry, ""));
        }

        return rows.OrderBy(r => r.AppId, StringComparer.OrdinalIgnoreCase).ToList();
    }

    [RelayCommand]
    private void AddExclusion()
    {
        var entry = NewExclusion.Trim();
        if (entry.Length == 0) return;

        if (Exclusions.Any(r => string.Equals(r.Entry, entry, StringComparison.OrdinalIgnoreCase)))
        {
            StatusMessage = $"{entry} is already excluded.";
            NewExclusion = "";
            return;
        }

        foreach (var row in ToRows(Exclusions.Select(r => r.Entry).Append(entry)))
            if (!Exclusions.Any(existing => existing.Entry == row.Entry))
                Exclusions.Add(row);

        NewExclusion = "";
        Save();
    }

    [RelayCommand]
    private void RemoveExclusion(ExclusionRow? row)
    {
        if (row is null) return;
        Exclusions.Remove(row);
        Save();
    }

    /// <summary>Exclude the app currently selected in the explorer - the common case, and much less
    /// error-prone than retyping a winget id.</summary>
    [RelayCommand]
    private void ExcludeSelected()
    {
        if (_catalog.SelectedApp is not { } tile)
        {
            StatusMessage = "Select an app on the Explorer surface first.";
            return;
        }
        NewExclusion = tile.Id;
        AddExclusion();
    }

    [RelayCommand]
    public void Save()
    {
        var s = _store.Load();

        s.NotifyThrottleHours = Math.Max(0, NotifyThrottleHours);
        s.ShowTrayIcon = ShowTrayIcon;
        s.StartWithWindows = StartWithWindows;
        s.MinimizeToTray = MinimizeToTray;
        s.CloseButton = CloseButton;
        // Stored as the effective value, so the label and the timer never disagree (0 = off).
        s.AutoRefreshMinutes = AppCatalogSettings.AutoRefreshInterval(AutoRefreshMinutes) is { } every
            ? (int)every.TotalMinutes
            : 0;
        AutoRefreshMinutes = s.AutoRefreshMinutes;
        s.StartMinimized = StartMinimized;
        s.LogLevel = LogLevel;
        s.LogPath = LogPath.Trim();
        s.Exclusions = Exclusions.Select(r => r.Entry).ToList();
        _store.Save(s);

        AtlasLog.Configure(s.LogPath, s.LogLevel);
        AtlasLog.Info($"Settings saved: {Exclusions.Count} exclusion(s), log level {LogLevel}.");

        // No "restart to apply" note any more: ApplySettings hands the saved object to the tray
        // manager, which turns its icon and the shutdown mode on or off there and then.
        _catalog.ApplySettings(s);
        StatusMessage = "Saved.";
    }

    [RelayCommand]
    private void OpenLogFolder() => Reveal(AtlasLog.Folder);

    [RelayCommand]
    private void OpenLog() => Reveal(EffectiveLogPath);

    /// <summary>Open a path in the shell. Best-effort: nothing here is worth an error dialog.</summary>
    private void Reveal(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
            {
                StatusMessage = $"Nothing at {path} yet.";
                return;
            }
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusMessage = $"Couldn't open {path}: {ex.Message}";
        }
    }
}
