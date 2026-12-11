using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Winstall.Models;
using Winstall.Services;

namespace Atlas;

/// <summary>One category section (header + its app tiles) in the catalog grid, and one row in the
/// explorer's rail.
///
/// Observable rather than a plain record because the rail shows how many of its apps need updating,
/// and that is not known when the category is built: detection runs asynchronously AFTER the
/// categories exist, and a pin toggle changes the answer later still. A computed
/// <c>Apps.Count(a =&gt; a.UpdateAvailable)</c> with no change notification would render 0 forever.
/// So the category subscribes to its own tiles and re-raises for itself - no call site has to
/// remember to poke it, which is the bug that shape of fix invites.</summary>
public sealed class CatalogCategory : ObservableObject, IDisposable
{
    public CatalogCategory(string name, IReadOnlyList<AppTileViewModel> apps)
    {
        Name = name;
        Apps = apps;
        foreach (var app in Apps) app.PropertyChanged += OnTileChanged;
    }

    public string Name { get; }
    public IReadOnlyList<AppTileViewModel> Apps { get; }
    public int Count => Apps.Count;

    /// <summary>How many of these apps have a newer version available, HELD APPS INCLUDED, so the
    /// rail's badges sum to the toolbar's update count and neither looks like a miscount. Which of
    /// them are held is shown by the row's own colour, not by excluding them here.</summary>
    public int UpdateCount => Apps.Count(a => a.UpdateAvailable);

    public bool HasUpdates => UpdateCount > 0;

    private void OnTileChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // IsPinned does not change UpdateCount (held apps count), but it does change the mix of
        // amber and slate rows inside the category, and a future badge may split them out.
        if (e.PropertyName is not (nameof(AppTileViewModel.UpdateAvailable) or nameof(AppTileViewModel.IsPinned)))
            return;

        OnPropertyChanged(nameof(UpdateCount));
        OnPropertyChanged(nameof(HasUpdates));
    }

    /// <summary>Stop listening. ApplyFilter builds NEW categories over the SAME reused tiles, so
    /// without this every filter toggle leaves a dead category subscribed to live tiles - a leak
    /// that also keeps raising for objects nothing renders any more.</summary>
    public void Dispose()
    {
        foreach (var app in Apps) app.PropertyChanged -= OnTileChanged;
    }
}

/// <summary>Standalone App Catalog mini-store: a category-grouped grid of a curated app catalog
/// (CuratedAppCatalog), plus a package explorer that live-searches every package manager present on
/// this device (winget + Microsoft Store + Chocolatey on Windows, Homebrew on macOS, APT on Linux).
/// Each tile auto-detects whether it's already installed and offers Install / Update / Uninstall,
/// routed back to the manager that produced it. All package logic lives in the Winstall engine.</summary>
public partial class AppCatalogViewModel : ObservableObject, IAppTileHost, IInstalledAppsHost
{
    private readonly PackageSourceRegistry _registry = new();
    private readonly DeployToolLauncher _deploy = new(AtlasConstants.DeployExeName, AtlasConstants.DeployExeOverrideVar);
    private readonly List<AppTileViewModel> _tiles = new();
    /// <summary>Every tile, grouped as it was loaded, BEFORE any view filter. Categories is the
    /// filtered projection of this; _tiles stays the full set, so the badge counts and "Update all"
    /// are unaffected by what the user has chosen to look at.</summary>
    private readonly List<(string Name, IReadOnlyList<AppTileViewModel> Tiles)> _groups = new();

    /// <summary>Settings as of the last load or save. Read here for the exclusion list, which
    /// decides which outdated apps are allowed to badge.</summary>
    private AppCatalogSettings _settings = PinMigration.LoadMigrated(new AppCatalogSettingsStore());
    private readonly InstallQueue _queue;
    private CancellationTokenSource? _searchCts;

    /// <summary>Raised while the queue has work, so an unattended run stands down only then - not
    /// merely because the window exists, which (with Atlas living in the tray) would be always.</summary>
    private readonly UiBusySignal _busySignal = new();

    /// <summary>The all-users half of Update all. Settable so tests can substitute schtasks and UAC.</summary>
    internal MachineUpdatePass MachinePass { get; set; } = new();

    /// <summary>Ops currently queued or running, newest last. Bound by the action bar so the user can
    /// see and cancel the batch.</summary>
    public ObservableCollection<AppOperation> ActiveOperations { get; } = new();

    public bool HasActiveOperations => ActiveOperations.Count > 0;

    /// <summary>"2 queued · Installing OBS Studio" - what the queue is doing right now.</summary>
    public string QueueSummary
    {
        get
        {
            if (ActiveOperations.Count == 0) return "";
            var running = ActiveOperations.FirstOrDefault(o => o.Status == AppOperationStatus.Running);
            var waiting = ActiveOperations.Count(o => o.Status is AppOperationStatus.Queued or AppOperationStatus.Preparing);
            var parts = new List<string>();
            if (waiting > 0) parts.Add($"{waiting} queued");
            if (running is not null) parts.Add($"{running.StatusLabel.TrimEnd('…')} {running.Tile.Name}");
            return string.Join(" · ", parts);
        }
    }

    private void RefreshQueueState()
    {
        _busySignal.Set(ActiveOperations.Count > 0);
        OnPropertyChanged(nameof(HasActiveOperations));
        OnPropertyChanged(nameof(QueueSummary));
        CancelAllCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The package-manager facets the explorer can scope a search to - one per manager
    /// actually installed on this box. Empty only if no supported manager is present.</summary>
    public ObservableCollection<SourceFacet> Sources { get; } = new();

    /// <summary>True when more than one manager is available, so the source facet is worth showing.</summary>
    public bool HasMultipleSources => Sources.Count > 1;

    /// <summary>Re-run the current search when the user toggles which managers to include.</summary>
    public void OnSourceFacetToggled()
    {
        if (!string.IsNullOrWhiteSpace(Query)) _ = SearchAsync();
    }

    private IReadOnlyList<string>? EnabledSourceIds()
    {
        var enabled = Sources.Where(s => s.Enabled).Select(s => s.Id).ToList();
        // None ticked (or no facets) => search every available manager.
        return enabled.Count == 0 || enabled.Count == Sources.Count ? null : enabled;
    }

    private IPackageSource? SourceFor(AppTileViewModel tile) => _registry.ById(tile.Source);

    private static bool IsWingetFamily(string source) => source is "winget" or "msstore";

    public ObservableCollection<CatalogCategory> Categories { get; } = new();

    /// <summary>The explorer's left rail: an "All apps" pseudo-category holding every visible tile,
    /// then the real categories. Kept separate from <see cref="Categories"/> because the grid renders
    /// one section per category - an "All apps" entry there would draw every app a second time.</summary>
    public ObservableCollection<CatalogCategory> RailCategories { get; } = new();

    /// <summary>The rail's first entry. A name rather than a flag, because the rail selection is
    /// restored by name across a filter toggle.</summary>
    internal const string AllCategoryName = "All apps";

    /// <summary>Explorer view: the category selected in the left rail. Drives the app list; selecting
    /// one auto-selects its first app so the detail pane is never blank.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExplorerApps))]
    private CatalogCategory? selectedCategory;

    /// <summary>Explorer view: the app selected in the middle list, shown large in the detail pane.</summary>
    [ObservableProperty] private AppTileViewModel? selectedApp;

    /// <summary>Which surface the window shows. Explorer is the default - it's the headline browse
    /// experience; the grid is the classic tile view; installed is everything on the machine,
    /// catalog or not; settings is the gear panel. The four bool projections exist so the XAML can
    /// bind IsVisible directly.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SettingsMode))]
    [NotifyPropertyChangedFor(nameof(ExplorerMode))]
    [NotifyPropertyChangedFor(nameof(GridMode))]
    [NotifyPropertyChangedFor(nameof(InstalledMode))]
    [NotifyCanExecuteChangedFor(nameof(CloseSettingsCommand))]
    private CatalogSurface surface = CatalogSurface.Explorer;

    public bool ExplorerMode => Surface == CatalogSurface.Explorer;
    public bool GridMode => Surface == CatalogSurface.Grid;
    public bool InstalledMode => Surface == CatalogSurface.Installed;
    public bool SettingsMode => Surface == CatalogSurface.Settings;

    /// <summary>The settings surface. Built lazily: it reads settings.json, and constructing it in
    /// this constructor would mean doing that before the catalog itself has loaded.</summary>
    public SettingsViewModel SettingsPage => _settingsPage ??= new SettingsViewModel(this);
    private SettingsViewModel? _settingsPage;

    /// <summary>Everything Windows reports as installed, with uninstall. Built lazily-scanned: the
    /// registry sweep only runs when the surface is first shown.</summary>
    public InstalledAppsViewModel Installed { get; }

    /// <summary>The apps shown in the explorer's middle list (the selected category's apps).</summary>
    public IReadOnlyList<AppTileViewModel> ExplorerApps => SelectedCategory?.Apps ?? System.Array.Empty<AppTileViewModel>();

    partial void OnSelectedCategoryChanged(CatalogCategory? value) =>
        SelectedApp = value?.Apps.Count > 0 ? value.Apps[0] : null;

    [RelayCommand]
    private void ShowExplorer() => Surface = CatalogSurface.Explorer;

    [RelayCommand]
    private void ShowGrid() => Surface = CatalogSurface.Grid;

    /// <summary>Where leaving settings puts you back. Settings is a surface rather than a dialog, so
    /// without this the only way out is the view switch - which means remembering which view you were
    /// in. Explorer is the seed value for the case where settings is somehow the first surface shown.</summary>
    private CatalogSurface _returnTo = CatalogSurface.Explorer;

    [RelayCommand]
    private void ShowSettingsPage()
    {
        // Record the origin BEFORE switching, and only from a non-settings surface: clicking the gear
        // twice must not make settings its own way back, which would strand you there.
        if (Surface != CatalogSurface.Settings) _returnTo = Surface;

        // Touch the property so the page exists before the view binds to it.
        _ = SettingsPage;
        Surface = CatalogSurface.Settings;
    }

    /// <summary>Leave settings for whichever surface you opened it from. Bound to the back button in
    /// the settings pane and to Escape.</summary>
    [RelayCommand(CanExecute = nameof(SettingsMode))]
    private void CloseSettings() => Surface = _returnTo;

    /// <summary>The gear button: into settings, or back out if you are already there. One command so
    /// the button is a true toggle and the XAML stays a single binding.</summary>
    [RelayCommand]
    private void ToggleSettingsPage()
    {
        if (SettingsMode) CloseSettings();
        else ShowSettingsPage();
    }

    [RelayCommand]
    private async Task ShowInstalled()
    {
        Surface = CatalogSurface.Installed;
        await Installed.EnsureLoadedAsync();
    }

    /// <summary>Whether this window is running as administrator. Since 1.8.0 that is the WRONG mode,
    /// not the fix it used to be: winget refuses to install or update an app installed just for this
    /// user from an administrator process (0x8A15007D), and Atlas now asks for administrator approval
    /// itself, only for the work that needs it. Settable so tests can exercise both states.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowElevationNotice))]
    private bool runningElevated = Elevation.IsElevated;

    /// <summary>The banner is a one-off, not a nag: dismissing it hides it for this run only.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowElevationNotice))]
    private bool elevationNoticeDismissed;

    public bool ShowElevationNotice => RunningElevated && !ElevationNoticeDismissed;

    public string ElevationNoticeText =>
        "Atlas is running as administrator, so apps installed just for you can't be installed or updated " +
        "from this window - winget refuses them. Close Atlas and open it normally: it asks for administrator " +
        "approval by itself, only for the apps that need it.";

    [RelayCommand]
    private void DismissElevationNotice() => ElevationNoticeDismissed = true;

    // ---- Draggable pane sizes -------------------------------------------------------------------
    //
    // Bound TwoWay to the Grid row/column definitions the splitters sit between: Avalonia's
    // GridSplitter writes the new size straight onto the RowDefinition/ColumnDefinition, so a OneWay
    // binding would be silently overwritten and never reach the settings file. The setters are the
    // only place a dragged size is persisted.
    //
    // GridLength is the type the definitions want; the settings file keeps plain doubles, so the
    // conversion lives here rather than leaking pixels into the JSON schema.

    private double _logPaneHeight;
    private double _explorerRailWidth;
    private double _explorerDetailWidth;

    /// <summary>Height of the log pane, as the Grid row wants it - and <c>0</c> while the log is
    /// hidden, so a collapsed log leaves no gap above the status bar. Resizing a hidden pane is
    /// ignored rather than persisted: the drag handle is hidden with it, so any value arriving then
    /// came from layout, not from the user.</summary>
    public GridLength LogRowHeight
    {
        get => ShowLog ? new GridLength(_logPaneHeight) : new GridLength(0);
        set
        {
            if (!ShowLog || value.IsAuto || value.IsStar) return;
            SetPaneSize(ref _logPaneHeight, value.Value, nameof(LogRowHeight),
                h => _settings.LogPaneHeight = h);
        }
    }

    public GridLength ExplorerRailWidth
    {
        get => new(_explorerRailWidth);
        set
        {
            if (value.IsAuto || value.IsStar) return;
            SetPaneSize(ref _explorerRailWidth, value.Value, nameof(ExplorerRailWidth),
                w => _settings.ExplorerRailWidth = w);
        }
    }

    public GridLength ExplorerDetailWidth
    {
        get => new(_explorerDetailWidth);
        set
        {
            if (value.IsAuto || value.IsStar) return;
            SetPaneSize(ref _explorerDetailWidth, value.Value, nameof(ExplorerDetailWidth),
                w => _settings.ExplorerDetailWidth = w);
        }
    }

    /// <summary>Store a dragged size and persist it. A drag produces a stream of values, so this is
    /// deliberately cheap and silent: no rescan, no status message, and a save failure is logged once
    /// rather than interrupting the drag.</summary>
    private void SetPaneSize(ref double field, double value, string propertyName, Action<double> onSettings)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || Math.Abs(field - value) < 0.5) return;

        field = value;
        onSettings(value);
        OnPropertyChanged(propertyName);
        SavePaneSizes();
    }

    private void SavePaneSizes()
    {
        try { new AppCatalogSettingsStore().Save(_settings); }
        catch (Exception ex) { AtlasLog.Warn($"Could not save pane sizes: {ex.Message}"); }
    }

    /// <summary>Put every pane back to the size it shipped with. Bound to a double-click on any
    /// splitter, which is the conventional way out of a layout you have dragged into a corner - and
    /// the only way back once a pane is dragged to its minimum.</summary>
    [RelayCommand]
    private void ResetPaneSizes()
    {
        _logPaneHeight = AppCatalogSettings.DefaultLogPaneHeight;
        _explorerRailWidth = AppCatalogSettings.DefaultExplorerRailWidth;
        _explorerDetailWidth = AppCatalogSettings.DefaultExplorerDetailWidth;

        _settings.LogPaneHeight = _logPaneHeight;
        _settings.ExplorerRailWidth = _explorerRailWidth;
        _settings.ExplorerDetailWidth = _explorerDetailWidth;

        OnPropertyChanged(nameof(LogRowHeight));
        OnPropertyChanged(nameof(ExplorerRailWidth));
        OnPropertyChanged(nameof(ExplorerDetailWidth));
        SavePaneSizes();
        StatusMessage = "Pane sizes reset.";
    }

    /// <summary>Load the saved pane sizes through the clamp, so a size from another window or a
    /// hand-edited file cannot restore the app into an unusable layout.</summary>
    private void LoadPaneSizes()
    {
        _logPaneHeight = _settings.EffectiveLogPaneHeight;
        _explorerRailWidth = _settings.EffectiveExplorerRailWidth;
        _explorerDetailWidth = _settings.EffectiveExplorerDetailWidth;
    }

    /// <summary>Scheduled-update settings (shown in the gear panel).</summary>
    public ScheduleSettingsViewModel Schedule { get; } = new();

    [ObservableProperty] private string query = "";

    /// <summary>A foreground search is running. Installs are NOT gated on this - they go on the
    /// queue, so searching and installing can happen at the same time.</summary>
    [ObservableProperty] private bool busy;
    [ObservableProperty] private string statusMessage = "";
    [ObservableProperty] private string installLog = "";
    /// <summary>Notifies LogRowHeight: hiding the log collapses its row to 0, and showing it again
    /// restores the dragged height, so the pane does not leave a gap when closed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogRowHeight))]
    private bool showLog;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdates))]
    [NotifyPropertyChangedFor(nameof(UpdatesLabel))]
    [NotifyPropertyChangedFor(nameof(HasNoUpdatesAndNoSelection))]
    [NotifyCanExecuteChangedFor(nameof(UpdateAllCommand))]
    private int updateCount;

    public bool HasUpdates => UpdateCount > 0;

    public string UpdatesLabel => UpdateCount == 1 ? "1 update available" : $"{UpdateCount} updates available";

    /// <summary>Of the badged updates, how many are held and so will NOT be taken by "Update all".
    /// Shown beside the updates chip so the two numbers reconcile - otherwise "3 updates available"
    /// followed by an Update all that moves two of them looks like a bug.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHeld))]
    [NotifyPropertyChangedFor(nameof(HeldLabel))]
    private int heldCount;

    public bool HasHeld => HeldCount > 0;

    public string HeldLabel => HeldCount == 1 ? "1 held" : $"{HeldCount} held";


    /// <summary>winget and the Microsoft Store share winget's scope behaviour; the other managers do
    /// not go through it at all.</summary>
    internal static bool IsWingetFamilySource(string source) => source is "winget" or "msstore";

    /// <summary>View filter, toggled by clicking the updates chip: show only the apps that have an
    /// update available. A view concern only - it never changes what "Update all" takes, which is
    /// selected from the unfiltered tile list.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdatesFilterHint))]
    private bool updatesOnly;

    public string UpdatesFilterHint => UpdatesOnly
        ? "Showing only apps with an update. Click to show the whole catalog again."
        : "Click to show only the apps with an update available.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(HasNoUpdatesAndNoSelection))]
    [NotifyPropertyChangedFor(nameof(InstallSelectedLabel))]
    [NotifyPropertyChangedFor(nameof(UninstallSelectedLabel))]
    [NotifyCanExecuteChangedFor(nameof(InstallSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(UninstallSelectedCommand))]
    private int selectedCount;

    public bool HasSelection => SelectedCount > 0;

    /// <summary>Only show the "all up to date" idle text when there's nothing else in the toolbar.</summary>
    public bool HasNoUpdatesAndNoSelection => !HasUpdates && !HasSelection;

    public string InstallSelectedLabel => $"Install selected ({SelectedCount})";

    public string UninstallSelectedLabel => $"Uninstall selected ({SelectedCount})";

    /// <summary>Recompute the selected-tile count - called by each tile when its checkbox toggles.</summary>
    public void OnTileSelectionChanged() => SelectedCount = _tiles.Count(t => t.IsSelected);

    public AppCatalogViewModel()
    {
        // Installs are serialized by the queue but prepared in parallel; every observable mutation is
        // marshalled back onto the UI thread because the workers run on the thread pool.
        _queue = new InstallQueue(
            new PackageOperationExecutor(_registry, _deploy, AppendLog, new ElevatedRunner()),
            AppendLog,
            action => Dispatcher.UIThread.Post(action));

        Installed = new InstalledAppsViewModel(this);

        foreach (var s in _registry.Available)
            Sources.Add(new SourceFacet(s.Id, s.DisplayName, this));

        LoadPaneSizes();

        CuratedAppCatalog.Load();
        ShowCurated();
        ApplyAutoRefresh(_settings.AutoRefreshMinutes);
    }

    public bool CanSearch => !Busy && !string.IsNullOrWhiteSpace(Query);

    public bool CanUpdateAll => HasUpdates && !MachinePassRunning;

    public bool CanInstallSelected => SelectedCount > 0;

    public bool CanUninstallSelected => SelectedCount > 0;

    partial void OnBusyChanged(bool value)
    {
        SearchCommand.NotifyCanExecuteChanged();
        // CheckNowCommand is notified below: CanRefresh reads Busy.
        CheckNowCommand.NotifyCanExecuteChanged();
    }
    partial void OnQueryChanged(string value) => SearchCommand.NotifyCanExecuteChanged();

    private void SetTiles(IReadOnlyList<(string Category, IReadOnlyList<PackageSearchResult> Apps)> groups)
    {
        _tiles.Clear();
        _groups.Clear();
        foreach (var (category, apps) in groups)
        {
            var tiles = apps.Select(p => new AppTileViewModel(p, this)).ToList();
            _tiles.AddRange(tiles);
            _groups.Add((category, tiles));
        }
        SelectedCount = 0; // fresh tiles start unselected
        // A fresh result set starts unfiltered. Detection has not run on these tiles yet, so an
        // "updates only" filter carried over from the previous view would show an empty catalog with
        // no obvious cause.
        UpdatesOnly = false;
        ApplyFilter();
    }

    /// <summary>Rebuild Categories from _groups through the current view filter, reusing the existing
    /// tile objects - rebuilding them would drop their detected install state and any selection.
    /// Empty categories are dropped rather than shown as bare headers.</summary>
    private void ApplyFilter()
    {
        var previousCategory = SelectedCategory?.Name;
        var previousApp = SelectedApp;

        // Categories listen to their tiles, and the tiles outlive the categories (they are reused;
        // rebuilding them would drop detected install state). Drop the old subscriptions before the
        // old categories go, or every filter toggle adds another dead listener per tile. Both
        // collections share objects, so some get released twice - "-=" twice is a no-op.
        foreach (var c in RailCategories) c.Dispose();
        foreach (var c in Categories) c.Dispose();

        Categories.Clear();
        foreach (var (name, tiles) in FilterGroups(_groups, UpdatesOnly, t => t.UpdateAvailable))
            Categories.Add(new CatalogCategory(name, tiles));

        // The rail gets "All apps" on top: the catalog is 84 apps across 9 categories, and wanting to
        // see the lot without clicking through every one of them is the obvious missing row. It is
        // built from the already-filtered categories, so it follows the updates filter too.
        RailCategories.Clear();
        var everything = Categories.SelectMany(c => c.Apps).ToList();
        if (everything.Count > 0) RailCategories.Add(new CatalogCategory(AllCategoryName, everything));
        foreach (var c in Categories) RailCategories.Add(c);

        // Keep the explorer rail/detail pointing at something real after every rebuild, and stay on
        // the same category and app where the filter still contains them.
        SelectedCategory = RailCategories.FirstOrDefault(c => c.Name == previousCategory)
                           ?? (RailCategories.Count > 0 ? RailCategories[0] : null);
        if (previousApp is not null && SelectedCategory?.Apps.Contains(previousApp) == true)
            SelectedApp = previousApp;
    }

    /// <summary>The filter itself: keep every item when the filter is off, only the matching ones
    /// when it is on, and drop a category that ends up empty rather than leaving a bare header
    /// behind. Generic and pure so the rule can be tested without a window, tiles or a package
    /// manager. Group order is preserved, because the category rail must not reshuffle under the
    /// user when they toggle the filter.</summary>
    internal static List<(string Name, IReadOnlyList<T> Items)> FilterGroups<T>(
        IEnumerable<(string Name, IReadOnlyList<T> Items)> groups, bool matchingOnly, Func<T, bool> match)
    {
        var kept = new List<(string, IReadOnlyList<T>)>();
        foreach (var (name, items) in groups)
        {
            var shown = matchingOnly ? (IReadOnlyList<T>)items.Where(match).ToList() : items;
            if (shown.Count == 0) continue;
            kept.Add((name, shown));
        }
        return kept;
    }

    /// <summary>Clicking the "N updates available" chip filters the catalog down to those apps, and
    /// clicking it again restores everything. If the user is on a surface the filter cannot show
    /// (installed apps, settings), move them to the explorer so the click visibly does something.</summary>
    [RelayCommand]
    private void ToggleUpdatesOnly()
    {
        UpdatesOnly = !UpdatesOnly;
        ApplyFilter();
        if (UpdatesOnly && (Surface == CatalogSurface.Installed || Surface == CatalogSurface.Settings))
            Surface = CatalogSurface.Explorer;
        StatusMessage = UpdatesOnly
            ? $"Showing only apps with an update: {UpdatesLabel}." +
              (HeldCount > 0 ? $" {HeldLabel} - those keep their version." : "")
            : "Showing every app in view.";
    }

    /// <summary>Shows the full curated catalog grouped by category - every app in catalog.json.</summary>
    [RelayCommand]
    private void ShowCurated()
    {
        Query = "";
        var groups = CuratedGroups();
        _showingCatalog = true;
        SetTiles(groups);
        StatusMessage = DescribeCatalog();
        _ = LoadDetectedThenRefreshAsync(groups);
    }

    /// <summary>Paint the curated catalog first, then fold in what is actually installed on this
    /// machine, then detect versions for the lot.
    ///
    /// Ordered that way on purpose: `winget list` takes seconds, and the window should not sit
    /// empty waiting for it. The curated tiles are already on screen by the time the detected ones
    /// join them.</summary>
    private async Task LoadDetectedThenRefreshAsync(
        IReadOnlyList<(string Category, IReadOnlyList<PackageSearchResult> Apps)> curated)
    {
        try { await MergeDetectedAsync(curated); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { AtlasLog.Warn($"Could not detect installed apps: {ex.Message}"); }

        await RefreshInstalledAsync();
    }

    /// <summary>Everything installed on this box that a package manager can actually act on, added
    /// to the catalog beside the curated apps.
    ///
    /// The catalog is a store of apps Dan chose; this is the other half - the apps the machine
    /// already has. Rows no manager claims are dropped by the engine, because an app nothing can
    /// install, upgrade or uninstall would get buttons that cannot work.</summary>
    private async Task MergeDetectedAsync(
        IReadOnlyList<(string Category, IReadOnlyList<PackageSearchResult> Apps)> curated)
    {
        var detected = await DetectAsync();
        _detectedIds = DetectedIdSet(detected);
        if (detected.Count == 0) return;
        ApplyDetected(curated, detected);
    }

    /// <summary>The curated catalog grouped by category, as package results.</summary>
    private static List<(string Category, IReadOnlyList<PackageSearchResult> Apps)> CuratedGroups() =>
        CuratedAppCatalog.All
            .GroupBy(a => a.Category)
            .Select(g => (g.Key, (IReadOnlyList<PackageSearchResult>)g.Select(CuratedAppCatalog.ToResult).ToList()))
            .ToList();

    /// <summary>Installed apps the catalog does not already cover, from every package manager.</summary>
    private async Task<List<PackageSearchResult>> DetectAsync()
    {
        var batches = await Task.WhenAll(_registry.Available.Select(async source =>
        {
            try { return await source.GetInstalledDetailedAsync(); }
            catch (OperationCanceledException) { throw; }
            catch { return (IReadOnlyList<PackageSearchResult>)Array.Empty<PackageSearchResult>(); }
        }));
        return DeduplicateAgainstCatalog(batches.SelectMany(b => b).ToList(), CuratedAppCatalog.All);
    }

    private void ApplyDetected(
        IReadOnlyList<(string Category, IReadOnlyList<PackageSearchResult> Apps)> curated,
        List<PackageSearchResult> detected)
    {

        // First sight of an app is the only moment a default hold may be applied: do it before the
        // tiles are built, so the held ones render held rather than flickering to held a moment later.
        if (PinMigration.ApplyFirstDetection(_settings, detected.Select(d => d.Id)))
        {
            try { new AppCatalogSettingsStore().Save(_settings); }
            catch (Exception ex) { AtlasLog.Warn($"Could not save first-detection holds: {ex.Message}"); }
        }

        SetTiles(MergeGroups(curated, detected));
        StatusMessage = $"{DescribeCatalog()} Plus {detected.Count} app(s) detected on this PC.";
    }

    /// <summary>Drop detected rows the catalog already covers. Id first, then DISPLAY NAME, because
    /// the same app can be installed under an id the catalog does not use: VLC ships here from the
    /// Microsoft Store as XPDM1ZW6815MQM while the catalog knows it as VideoLAN.VLC, and matching on
    /// id alone would give it two tiles with two versions. The curated entry wins - it carries the
    /// category, the icon and any policy.</summary>
    internal static List<PackageSearchResult> DeduplicateAgainstCatalog(
        IReadOnlyList<PackageSearchResult> detected, IEnumerable<CuratedApp> curated)
    {
        // Compared in squashed form, because no two managers agree on how to write a name. winget
        // has "Discord.Discord" displayed as "Discord"; Chocolatey has no display name at all and
        // reports its id, "discord.install". Raw matching gives Discord two tiles.
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var app in curated)
        {
            Remember(known, app.WingetId);
            Remember(known, LastSegment(app.WingetId));
            Remember(known, app.DisplayName);
        }

        var kept = new List<PackageSearchResult>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in detected)
        {
            var byId = DetectedAppClassifier.Squash(row.Id);
            var byName = DetectedAppClassifier.Squash(row.Name);
            var byTail = DetectedAppClassifier.Squash(LastSegment(row.Id));

            if (known.Contains(byId) || known.Contains(byName) || known.Contains(byTail)) continue;

            // Two managers carrying the same app under their own ids (winget "Discord.Discord",
            // choco "discord.install") must also collapse to one tile, not just against the catalog.
            var key = byName.Length > 0 ? byName : byId;
            if (!seen.Add(key)) continue;
            if (byId.Length > 0 && byId != key && !seen.Add(byId)) continue;

            kept.Add(row);
        }
        return kept;

        static void Remember(HashSet<string> set, string? value)
        {
            var squashed = DetectedAppClassifier.Squash(value);
            if (squashed.Length > 0) set.Add(squashed);
        }

        static string LastSegment(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return "";
            var at = id.LastIndexOf('.');
            return at >= 0 && at < id.Length - 1 ? id[(at + 1)..] : id;
        }
    }

    /// <summary>Fold detected apps into the curated category list: into an existing category when the
    /// classifier maps them to one, otherwise into new categories appended at the end. Curated
    /// categories keep their order and their apps stay first within them, so adding detection never
    /// reshuffles the catalog you already knew.</summary>
    internal static List<(string Category, IReadOnlyList<PackageSearchResult> Apps)> MergeGroups(
        IReadOnlyList<(string Category, IReadOnlyList<PackageSearchResult> Apps)> curated,
        IReadOnlyList<PackageSearchResult> detected)
    {
        var merged = curated.Select(g => (g.Category, Apps: g.Apps.ToList())).ToList();
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < merged.Count; i++) index[merged[i].Category] = i;

        foreach (var row in detected)
        {
            var category = DetectedAppClassifier.MapCategory(row.Id);
            if (!index.TryGetValue(category, out var at))
            {
                merged.Add((category, new List<PackageSearchResult>()));
                at = merged.Count - 1;
                index[category] = at;
            }
            merged[at].Apps.Add(row);
        }

        return merged
            .Select(g => (g.Category, (IReadOnlyList<PackageSearchResult>)g.Apps))
            .ToList();
    }

    /// <summary>The status line for the curated view: how many apps, and whether they came from the
    /// editable file or the built-in list. Any problem with the file is reported here rather than
    /// swallowed, since a typo otherwise looks like apps silently vanishing.</summary>
    internal static string DescribeCatalog()
    {
        var count = CuratedAppCatalog.All.Count;
        var load = CuratedAppCatalog.LastLoad;
        var source = load?.Origin == CatalogOrigin.File ? "catalog.json" : "the built-in catalog";

        // Name the overlay only when it actually did something, so an untouched template never
        // adds noise - but when it HAS changed the catalog, say so, because a missing app is
        // otherwise indistinguishable from a bug.
        var custom = load?.Overlay?.Describe() is { Length: > 0 } d
            ? $" plus {CatalogOverlay.FileName} ({d})"
            : "";
        var baseLine = $"{count} apps from {source}{custom}. Search to find more.";
        return load?.Warning is { Length: > 0 } warning ? $"{baseLine} {warning}" : baseLine;
    }

    /// <summary>Re-read %APPDATA%\Atlas\catalog.json, so editing the file doesn't need a restart.</summary>
    [RelayCommand]
    private void ReloadCatalog()
    {
        CuratedAppCatalog.Load();
        ShowCurated();
    }

    /// <summary>Open the folder holding the catalog and settings files, so the file the status line
    /// mentions is actually findable.</summary>
    [RelayCommand]
    private void OpenCatalogFolder()
    {
        try
        {
            var dir = System.IO.Path.GetDirectoryName(new CatalogStore().Path);
            if (dir is null) return;
            System.IO.Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusMessage = $"Couldn't open the catalog folder: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanSearch))]
    private async Task SearchAsync()
    {
        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;

        Busy = true;
        StatusMessage = $"Searching for \"{Query}\"...";
        try
        {
            var found = await _registry.SearchAsync(Query, EnabledSourceIds(), ct);
            if (ct.IsCancellationRequested) return;

            var groups = found
                .GroupBy(r => r.Source)
                .Select(g => (SourceLabel(g.Key), (IReadOnlyList<PackageSearchResult>)g.ToList()))
                .ToList();
            _showingCatalog = false;
            SetTiles(groups);
            StatusMessage = found.Count == 0
                ? $"No packages found for \"{Query}\"."
                : $"{found.Count} result(s) for \"{Query}\".";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { StatusMessage = $"Search failed: {ex.Message}"; }
        finally { Busy = false; }

        await RefreshInstalledAsync();
    }

    /// <summary>Ask every package manager on the box what it has installed and what it has a newer
    /// version for, then flag each visible tile as installed (with version), up to date, or
    /// update-available (installed → available).
    ///
    /// Was winget-only: upgrade detection went straight to InstalledPackagesService, so a Chocolatey,
    /// Homebrew or APT app could show as installed but never badge and never join "Update all". It
    /// now goes through the registry, which fans out across every available source.</summary>
    private async Task RefreshInstalledAsync()
    {
        try
        {
            _lastInstalled = await _registry.GetInstalledAsync();
            _lastUpgrades = await _registry.GetUpgradesAsync();
            RecomputeFromCached();
        }
        catch (Exception ex)
        {
            // Detection is best-effort; tiles just stay "Available". Still worth a log line, since a
            // badge count that is silently always zero is otherwise indistinguishable from "nothing
            // to do".
            AtlasLog.Warn($"Detection failed: {ex.Message}");
        }
    }

    /// <summary>The results of the last scan. Kept so that a change which only alters how results are
    /// FILTERED - a pin, an exclusion - can be applied without asking every package manager again.
    /// Null until the first scan completes.</summary>
    private IReadOnlyDictionary<string, string>? _lastInstalled;
    private IReadOnlyDictionary<string, PackageUpgrade>? _lastUpgrades;

    /// <summary>Fill the detection cache without running a scan, then derive from it.
    ///
    /// Test seam. The real cache is filled by <see cref="RefreshInstalledAsync"/>, which shells out to
    /// every package manager on the box - not something a unit test can do, and the whole point of the
    /// cache is that most things no longer need to.</summary>
    internal void SeedDetection(
        IReadOnlyDictionary<string, string> installed,
        IReadOnlyDictionary<string, PackageUpgrade> upgrades)
    {
        _lastInstalled = installed;
        _lastUpgrades = upgrades;
        RecomputeFromCached();
    }

    /// <summary>Re-derive every tile's installed/update state, the badge counts and the filter from the
    /// last scan, without re-running one.
    ///
    /// Split out of <see cref="RefreshInstalledAsync"/> because saving settings used to trigger a full
    /// rescan: 7-11s of shelling out to winget and Chocolatey to answer a question the settings cannot
    /// change. Nothing in the settings panel alters what is installed - pins and exclusions only change
    /// what is shown - so the cached lists are still correct and only the derivation needs redoing.</summary>
    private void RecomputeFromCached()
    {
        var installed = _lastInstalled;
        var upgrades = _lastUpgrades;
        if (installed is null || upgrades is null) return;

        try
        {
            var sameVersion = 0;
            // One registry pass for the whole catalog: which installed apps are registered for all
            // users. That no longer BLOCKS anything - Update all sends them through the elevated pass -
            // but it decides which pass, because the per-user half must never run elevated.
            var machineOnly = OperatingSystem.IsWindows()
                ? MachineScopeDetector.MachineOnlyDisplayNames()
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in _tiles)
            {
                var isInstalled = installed.TryGetValue(t.Id, out var ver);
                t.SetInstalled(isInstalled, ver ?? "");

                upgrades.TryGetValue(t.Id, out var up);
                var offered = up?.AvailableVersion;
                // A pin deliberately does NOT feed PendingUpdateVersion: a held app still badges,
                // so you can see the update you are choosing not to take. It is Update all and the
                // unattended paths that skip it, not the badge.
                t.IsPinned = _settings.IsPinned(t.Id);
                var pending = PendingUpdateVersion(
                    isInstalled, ver, offered, _settings.IsExcluded(t.Id, offered));

                // ALWAYS call this, including with null: it is the only thing that clears a badge.
                t.SetUpdate(pending is not null, pending ?? "");

                // winget's own name for an ARP-matched package is the uninstall entry's DisplayName,
                // which is what the registry is keyed by; the catalog's display name is a label we
                // chose and need not match. Prefer winget's, fall back to ours.
                t.IsMachineScope = isInstalled &&
                    UpdateScopeRouter.ScopeOf(t.Source, up?.Name ?? t.Name, machineOnly) == UpdateScope.Machine;
                t.NeedsAdminToUpdate = false;

                if (offered is not null && pending is null && isInstalled
                    && !_settings.IsExcluded(t.Id, offered)) sameVersion++;
            }
            UpdateCount = _tiles.Count(t => t.UpdateAvailable);
            HeldCount = _tiles.Count(t => t.UpdateAvailable && t.IsPinned);
            // The filter is built on UpdateAvailable, which has just been recomputed, so the view has
            // to be rebuilt too. And if nothing is outdated any more the chip is hidden - leaving the
            // filter on would strand the user in an empty catalog with nothing left to click.
            if (UpdatesOnly)
            {
                if (UpdateCount == 0) UpdatesOnly = false;
                ApplyFilter();
            }
            AtlasLog.Info($"Detection: {installed.Count} installed, {upgrades.Count} outdated, " +
                          $"{UpdateCount} badged after exclusions" +
                          (HeldCount > 0 ? $", {HeldCount} of them held" : "") +
                          $", {_tiles.Count(t => t.UpdateAvailable && t.IsMachineScope)} of them installed for all users" +
                          (sameVersion > 0 ? $", {sameVersion} ignored as not actually newer." : "."));
        }
        catch (Exception ex)
        {
            AtlasLog.Warn($"Recomputing detection failed: {ex.Message}");
        }
    }

    /// <summary>Put one op or a whole batch on the queue, track them for the action bar, and report
    /// the outcome when they finish. Returns when the batch is done, but nothing is blocked while it
    /// runs: the work happens on the queue's own workers, so the user can keep browsing, searching,
    /// and queueing more apps.</summary>
    private async Task QueueAsync(params AppOperation[] ops)
    {
        if (ops.Length == 0) return;

        ShowLog = true;
        if (ActiveOperations.Count == 0) InstallLog = ""; // fresh log per batch, not per app
        foreach (var op in ops)
        {
            op.Tile.AttachOperation(op);
            op.PropertyChanged += OnOperationProgress;
            ActiveOperations.Add(op);
        }
        RefreshQueueState();

        await _queue.EnqueueAsync(ops);

        foreach (var op in ops)
        {
            op.PropertyChanged -= OnOperationProgress;
            ActiveOperations.Remove(op);
        }
        RefreshQueueState();
        StatusMessage = Summarize(ops);

        await RefreshInstalledAsync();
    }

    private void OnOperationProgress(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
        RefreshQueueState();

    /// <summary>One line describing how a finished batch went.</summary>
    private static string Summarize(IReadOnlyList<AppOperation> ops)
    {
        if (ops.Count == 1)
        {
            var only = ops[0];
            return only.Status switch
            {
                AppOperationStatus.Done => $"{only.Tile.Name}: {only.Message}",
                AppOperationStatus.Skipped => only.Message,
                AppOperationStatus.Cancelled => $"{only.Tile.Name}: cancelled.",
                _ => $"{only.Verb} failed for {only.Tile.Name}: {only.Message}",
            };
        }

        var ok = ops.Count(o => o.Status == AppOperationStatus.Done);
        var failed = ops.Count(o => o.Status == AppOperationStatus.Failed);
        var cancelled = ops.Count(o => o.Status == AppOperationStatus.Cancelled);
        var skipped = ops.Count(o => o.Status == AppOperationStatus.Skipped);
        var parts = new List<string> { $"{ok} succeeded" };
        if (failed > 0) parts.Add($"{failed} failed");
        if (skipped > 0) parts.Add($"{skipped} skipped");
        if (cancelled > 0) parts.Add($"{cancelled} cancelled");
        return string.Join(", ", parts) + (failed > 0 || skipped > 0 ? " (see the log)." : ".");
    }

    public Task InstallAsync(AppTileViewModel tile) =>
        QueueAsync(new AppOperation(tile, DeployOperation.Install));

    public Task UpdateAsync(AppTileViewModel tile) =>
        QueueAsync(new AppOperation(tile, DeployOperation.Upgrade));

    public Task UninstallAsync(AppTileViewModel tile) =>
        QueueAsync(new AppOperation(tile, DeployOperation.Uninstall));

    /// <summary>Hold this app at its installed version, or release it, and persist it. Read-modify-
    /// write against the store rather than against the cached snapshot, so a pin set here doesn't
    /// clobber a setting changed on the Settings page since this view model loaded.</summary>
    public void TogglePin(AppTileViewModel tile)
    {
        var store = new AppCatalogSettingsStore();
        var settings = store.Load();
        var nowPinned = !settings.IsPinned(tile.Id);

        settings.Pins.RemoveAll(p => string.Equals(p?.Trim(), tile.Id, StringComparison.OrdinalIgnoreCase));
        if (nowPinned) settings.Pins.Add(tile.Id);

        try
        {
            store.Save(settings);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not save the hold: {ex.Message}";
            AtlasLog.Warn($"Pin toggle failed for {tile.Id}: {ex.Message}");
            return;
        }

        _settings = settings;
        tile.IsPinned = nowPinned;
        HeldCount = _tiles.Count(t => t.UpdateAvailable && t.IsPinned);
        StatusMessage = nowPinned
            ? $"{tile.Name} is held at its installed version. It will still badge, but no automatic update will take it."
            : $"{tile.Name} is no longer held.";
        AtlasLog.Info($"{tile.Id} {(nowPinned ? "held" : "released")}.");
    }

    /// <summary>The version a tile should badge as available, or null for "no update".
    ///
    /// Pure so it can be tested without winget on the box. Two things it has to get right, both of
    /// which were bugs:
    ///   1. It must return null (not "leave it alone") when there is nothing to offer. The caller
    ///      feeds that straight to SetUpdate, so an app that has just been updated clears its badge.
    ///      Previously the clearing branch simply did not exist, so a tile kept saying "Update" for
    ///      the rest of the session after you updated it.
    ///   2. An offered version that is not actually newer is not an update. winget will happily
    ///      report a package as upgradable from 7.5.1 to 7.5.1; that produced the giveaway
    ///      "Update - 7.5.1 -> 7.5.1" label.</summary>
    internal static string? PendingUpdateVersion(
        bool isInstalled, string? installedVersion, string? availableVersion, bool isExcluded) =>
        isInstalled && !isExcluded && VersionCompare.IsNewer(availableVersion, installedVersion)
            ? availableVersion
            : null;

    /// <summary>The toolbar's Refresh (and the tray's "Check for updates now"): pick up apps installed
    /// or removed outside Atlas, then re-check every version.</summary>
    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task CheckNow() => RefreshAsync(userInitiated: true);

    public bool CanRefresh => !Busy && !Refreshing;

    /// <summary>A refresh is running; the button greys out and the timer skips.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckNowCommand))]
    private bool refreshing;

    /// <summary>When the last refresh finished, for the toolbar's "Refreshed 10:42".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastRefreshedLabel))]
    private DateTime? lastRefreshed;

    public string LastRefreshedLabel => LastRefreshed is { } t ? $"Refreshed {t:t}" : "";

    /// <summary>True while the tiles are the catalog (plus detected apps) rather than search results,
    /// which a refresh must not swap back to the catalog under the user.</summary>
    private bool _showingCatalog;

    /// <summary>Ids of the detected (non-catalog) apps the tiles were last built from.</summary>
    private HashSet<string>? _detectedIds;

    /// <summary>One refresh, from the button or the timer. Returns false when it did not run.
    /// The timer stands down while a search or a queued job is running; a click only for a search
    /// (the queue's jobs keep their tiles - see <see cref="ShouldRebuildDetected"/>).</summary>
    internal async Task<bool> RefreshAsync(bool userInitiated)
    {
        if (Refreshing || Busy) return false;
        if (!userInitiated && HasActiveOperations) return false;

        Refreshing = true;
        try
        {
            if (userInitiated) StatusMessage = "Refreshing...";
            if (_showingCatalog)
            {
                try { await RemergeDetectedAsync(); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { AtlasLog.Warn($"Could not re-detect installed apps: {ex.Message}"); }
            }
            await RefreshInstalledAsync();
            LastRefreshed = DateTime.Now;
            if (userInitiated) StatusMessage = UpdateCount == 0 ? "Everything is up to date." : $"{UpdatesLabel}.";
            else AtlasLog.Info($"Automatic refresh: {UpdateCount} update(s) available.");
            return true;
        }
        finally { Refreshing = false; }
    }

    /// <summary>Rebuild the tiles only when the set of detected apps actually changed: a rebuild
    /// drops ticked selections, and queued jobs hold their tiles. When it can't rebuild yet, the
    /// remembered set is left alone so the next refresh tries again.</summary>
    private async Task RemergeDetectedAsync()
    {
        var detected = await DetectAsync();
        var ids = DetectedIdSet(detected);
        if (!ShouldRebuildDetected(_detectedIds, ids, SelectedCount, HasActiveOperations)) return;

        var keepUpdatesOnly = UpdatesOnly;
        var keepApp = SelectedApp?.Id;

        _detectedIds = ids;
        ApplyDetected(CuratedGroups(), detected);
        if (_lastInstalled is not null && _lastUpgrades is not null) RecomputeFromCached();

        // SetTiles clears the updates filter (right for a new view, wrong for a refresh of this one).
        if (keepUpdatesOnly)
        {
            UpdatesOnly = true;
            ApplyFilter();
        }
        if (keepApp is not null && SelectedCategory?.Apps.FirstOrDefault(t => t.Id == keepApp) is { } app)
            SelectedApp = app;
    }

    internal static HashSet<string> DetectedIdSet(IEnumerable<PackageSearchResult> detected) =>
        new(detected.Select(d => $"{d.Source}:{d.Id}"), StringComparer.OrdinalIgnoreCase);

    /// <summary>Pure: rebuild when the detected set changed, and nothing is selected or queued.</summary>
    internal static bool ShouldRebuildDetected(
        ISet<string>? previous, ISet<string> current, int selectedCount, bool operationsActive)
    {
        if (previous is not null && previous.SetEquals(current)) return false;
        return selectedCount == 0 && !operationsActive;
    }

    // --- automatic refresh -----------------------------------------------------------------------

    private System.Threading.Timer? _autoRefreshTimer;

    /// <summary>The polling interval in force, or null when off. Exposed for tests.</summary>
    internal TimeSpan? AutoRefreshEvery { get; private set; }

    /// <summary>(Re)start the polling timer for a minutes setting; 0 stops it. Each tick posts to the
    /// UI thread, where <see cref="RefreshAsync"/> skips if anything is busy.</summary>
    internal void ApplyAutoRefresh(int minutes)
    {
        var every = AppCatalogSettings.AutoRefreshInterval(minutes);
        if (every == AutoRefreshEvery && (_autoRefreshTimer is not null || every is null)) return;

        _autoRefreshTimer?.Dispose();
        _autoRefreshTimer = null;
        AutoRefreshEvery = every;
        if (every is not { } period) return;

        _autoRefreshTimer = new System.Threading.Timer(
            _ => Dispatcher.UIThread.Post(() => _ = RefreshAsync(userInitiated: false)),
            null, period, period);
    }

    /// <summary>Queue an update for every outdated app on show. Scoped to the visible tiles, which is
    /// what the "N updates available" badge counts; a per-app failure doesn't stop the others.</summary>
    [RelayCommand(CanExecute = nameof(CanUpdateAll))]
    private async Task UpdateAll()
    {
        // Held apps are filtered out HERE, explicitly - not via UpdateAvailable. They badge on
        // purpose, so selecting on the badge (which is all this used to do) would sweep every held
        // app straight back into the batch the pin exists to keep it out of.
        var held = _tiles.Count(t => t.UpdateAvailable && t.IsPinned);
        var targets = _tiles.Where(t => IsAutoUpdateTarget(t.UpdateAvailable, t.IsPinned, t.Busy)).ToList();
        var (mine, allUsers) = SplitByScope(targets, t => t.IsMachineScope);

        if (mine.Count == 0 && allUsers.Count == 0)
        {
            StatusMessage = held > 0
                ? $"Nothing to update - {held} app(s) are held. Update a held app from its own tile."
                : "Nothing to update.";
            return;
        }
        if (held > 0) StatusMessage = $"Updating {targets.Count} app(s); {held} held, left alone.";

        // Two halves, because winget will not let one process do both: apps installed just for you
        // run here, with normal rights; apps installed for all users (and Chocolatey) run elevated.
        if (mine.Count > 0)
            await QueueAsync(mine.Select(t => new AppOperation(t, DeployOperation.Upgrade) { Quiet = true }).ToArray());

        if (allUsers.Count > 0)
            await RunMachinePassAsync(allUsers.Count);
    }

    /// <summary>Partition update targets into the normal-rights half and the elevated half. Pure.</summary>
    internal static (List<T> User, List<T> Machine) SplitByScope<T>(IEnumerable<T> targets, Func<T, bool> isMachineScope)
    {
        var user = new List<T>();
        var machine = new List<T>();
        foreach (var t in targets) (isMachineScope(t) ? machine : user).Add(t);
        return (user, machine);
    }

    /// <summary>True while the all-users pass runs, so Update all cannot be started twice.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpdateAllCommand))]
    private bool machinePassRunning;

    private async Task RunMachinePassAsync(int count)
    {
        MachinePassRunning = true;
        ShowLog = true;
        StatusMessage = $"Updating {count} app(s) installed for all users...";
        var logPath = System.IO.Path.Combine(new AppCatalogSettingsStore().DirectoryPath, "scheduled-update.log");
        var before = FileLength(logPath);
        try
        {
            var outcome = await MachinePass.RunAsync(AppendLog);
            AppendNewLogText(logPath, before);
            StatusMessage = outcome switch
            {
                MachinePassOutcome.Declined =>
                    "Apps installed for all users were not updated - administrator approval was declined.",
                MachinePassOutcome.Failed =>
                    "Some apps installed for all users could not be updated - see the log.",
                _ => "Apps installed for all users: update finished.",
            };
        }
        catch (Exception ex)
        {
            AtlasLog.Error("All-users update pass failed", ex);
            StatusMessage = $"Updating apps installed for all users failed: {ex.Message}";
        }
        finally
        {
            MachinePassRunning = false;
        }
        await RefreshInstalledAsync();
    }

    private static long FileLength(string path)
    {
        try { return System.IO.File.Exists(path) ? new System.IO.FileInfo(path).Length : 0; }
        catch { return 0; }
    }

    /// <summary>Show what the elevated pass wrote, since its own output cannot cross the elevation
    /// boundary: it logs to scheduled-update.log, and this appends whatever is new.</summary>
    private void AppendNewLogText(string path, long from)
    {
        try
        {
            if (!System.IO.File.Exists(path)) return;
            using var fs = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read,
                System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete);
            if (fs.Length <= from) return;
            fs.Seek(from, System.IO.SeekOrigin.Begin);
            using var reader = new System.IO.StreamReader(fs);
            var text = reader.ReadToEnd();
            Dispatcher.UIThread.Post(() => InstallLog += text);
        }
        catch { /* the log is a convenience */ }
    }

    /// <summary>Queue an install for every selected app that isn't already installed. Goes through the
    /// same path as a single install, so the close-apps/defer UX applies here too.</summary>
    [RelayCommand(CanExecute = nameof(CanInstallSelected))]
    private Task InstallSelected()
    {
        var targets = _tiles.Where(t => t.IsSelected && !t.IsInstalled && !t.Busy).ToList();
        var alreadyInstalled = _tiles.Count(t => t.IsSelected && t.IsInstalled);
        if (targets.Count == 0)
        {
            StatusMessage = alreadyInstalled > 0
                ? "The selected app(s) are already installed."
                : "No installable apps selected.";
            return Task.CompletedTask;
        }

        var ops = targets.Select(t => new AppOperation(t, DeployOperation.Install) { Quiet = true }).ToArray();
        ClearSelectionInternal();
        return QueueAsync(ops);
    }

    /// <summary>Which tiles "Update all" acts on. Pure, because this is the rule that decides
    /// whether a hold actually holds: selecting on <paramref name="updateAvailable"/> alone - which
    /// is all this used to do - sweeps every held app back into the batch, since a held app badges
    /// on purpose. The pin check has to be here and not in the badge.</summary>
    internal static bool IsAutoUpdateTarget(
        bool updateAvailable, bool isPinned, bool busy, bool needsAdminToUpdate = false) =>
        updateAvailable && !isPinned && !busy && !needsAdminToUpdate;

    /// <summary>Which selected tiles a bulk uninstall should actually act on: installed ones that
    /// aren't already mid-operation. Pure so the rule is testable without winget on the box.</summary>
    internal static bool IsUninstallTarget(bool isSelected, bool isInstalled, bool busy) =>
        isSelected && isInstalled && !busy;

    /// <summary>Queue an uninstall for every selected app that is actually installed. Same queue and
    /// same deploy semantics as a single-tile uninstall, so blocker detection and exit-code handling
    /// apply; apps in the selection that aren't installed are skipped rather than failing the batch.</summary>
    [RelayCommand(CanExecute = nameof(CanUninstallSelected))]
    private Task UninstallSelected()
    {
        var targets = _tiles.Where(t => IsUninstallTarget(t.IsSelected, t.IsInstalled, t.Busy)).ToList();
        if (targets.Count == 0)
        {
            StatusMessage = _tiles.Any(t => t.IsSelected)
                ? "None of the selected app(s) are installed."
                : "No apps selected.";
            return Task.CompletedTask;
        }

        var ops = targets.Select(t => new AppOperation(t, DeployOperation.Uninstall) { Quiet = true }).ToArray();
        ClearSelectionInternal();
        return QueueAsync(ops);
    }

    /// <summary>Cancel everything still queued or running.</summary>
    [RelayCommand(CanExecute = nameof(HasActiveOperations))]
    private void CancelAll() => _queue.CancelAll(ActiveOperations.ToList());

    [RelayCommand]
    private void ClearSelection() => ClearSelectionInternal();

    private void ClearSelectionInternal()
    {
        foreach (var t in _tiles) t.IsSelected = false;
        SelectedCount = 0;
    }

    [RelayCommand]
    private void ToggleLog() => ShowLog = !ShowLog;

    /// <summary>Every engine log line goes to both the UI pane and the file, so the pane the user
    /// is watching and the log they send you afterwards say the same thing.</summary>
    private void AppendLog(string line)
    {
        AtlasLog.Info(line);
        Dispatcher.UIThread.Post(() => InstallLog += line + Environment.NewLine);
    }

    /// <summary>Re-read settings that affect this view model after the settings page saves. Only
    /// exclusions need acting on; everything else is read where it is used.</summary>
    public void ApplySettings(AppCatalogSettings settings)
    {
        _settings = settings;
        // The settings object is replaced wholesale, so the cached pane sizes would otherwise be
        // written back from a stale copy on the next drag.
        LoadPaneSizes();
        OnPropertyChanged(nameof(LogRowHeight));
        OnPropertyChanged(nameof(ExplorerRailWidth));
        OnPropertyChanged(nameof(ExplorerDetailWidth));

        // Pins and exclusions change what is SHOWN, not what is installed, so the last scan is still
        // valid: re-derive from it instead of spending 7-11s asking every package manager again. Only
        // fall back to a real scan if none has finished yet, so a save before first detection still
        // leaves the badges correct.
        if (_lastInstalled is not null && _lastUpgrades is not null) RecomputeFromCached();
        else _ = RefreshInstalledAsync();

        ApplyAutoRefresh(settings.AutoRefreshMinutes);
        SettingsApplied?.Invoke(settings);
    }

    /// <summary>Raised after a settings save has been applied, carrying the saved object. What
    /// listens is the tray manager, which owns behaviour outside this view model's reach (the
    /// notification-area icon and the shutdown mode) and would otherwise be holding the settings
    /// object from startup.</summary>
    public event Action<AppCatalogSettings>? SettingsApplied;

    internal static string SourceLabel(string source) => source switch
    {
        "msstore" => "Microsoft Store",
        "winget" => "winget",
        "chocolatey" => "Chocolatey",
        "brew" => "Homebrew",
        "apt" => "APT",
        _ => source,
    };

    // ---- IInstalledAppsHost ------------------------------------------------------------------

    /// <summary>Uninstall one row of the installed-apps list.
    ///
    /// Two paths, deliberately. A row that matches the catalog is uninstalled through its package
    /// manager on the shared queue, so it gets the same deploy semantics (blocker detection, exit-code
    /// handling) and the catalog tiles update afterwards. Anything else only has what the registry
    /// recorded, so we run that command ourselves.</summary>
    public async Task UninstallAsync(InstalledAppRow row)
    {
        if (row.Busy) return;

        var curated = row.App.Curated;

        // A winget-sourced app whose own entry registers a quiet uninstall is removed through that
        // entry rather than through winget. `winget uninstall --silent` does NOT reliably pass the
        // registered QuietUninstallString on to an ARP-matched package - it ran darktable's plain
        // UninstallString, so Inno's "are you sure you want to completely remove" box appeared in the
        // middle of an unattended run. We hold the quiet string already; use it.
        //
        // Scoped to winget deliberately. Chocolatey keeps its own package state, so going around it
        // would leave choco believing the app is still there; msstore apps have no ARP command at all.
        if (curated is not null
            && string.Equals(curated.Source, "winget", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(row.App.QuietUninstallString))
        {
            await RunRegistryUninstallAsync(row);
            return;
        }

        if (curated is not null)
        {
            row.Busy = true;
            row.Status = "Uninstalling…";
            try
            {
                var tile = _tiles.FirstOrDefault(t =>
                               string.Equals(t.Id, curated.WingetId, StringComparison.OrdinalIgnoreCase))
                           ?? new AppTileViewModel(CuratedAppCatalog.ToResult(curated), this);
                var op = new AppOperation(tile, DeployOperation.Uninstall) { Quiet = true };
                await QueueAsync(op);
                Finish(row, op.Status == AppOperationStatus.Done, op.Message);
            }
            finally
            {
                row.Busy = false;
            }
            return;
        }

        await RunRegistryUninstallAsync(row);
    }

    /// <summary>Run the uninstall command the installer registered. Quiet when the app published a
    /// QuietUninstallString, otherwise the vendor's own UI appears - which is the honest behaviour,
    /// since forcing silent switches onto an arbitrary EXE is how you get a hung uninstall.</summary>
    private async Task RunRegistryUninstallAsync(InstalledAppRow row)
    {
        var command = UninstallStringParser.For(row.App, quiet: true);
        if (command is null)
        {
            row.Status = "No usable uninstall command is registered for this app.";
            AppendLog($"Uninstall {row.Name}: no usable uninstall command ({row.App.UninstallString}).");
            return;
        }

        row.Busy = true;
        row.Status = "Uninstalling…";
        ShowLog = true;
        AppendLog($"Uninstalling {row.Name}: {command.Display}");
        try
        {
            var exit = await new InstallerRunner()
                .RunProcessAsync(command.FileName, command.Arguments, AppendLog);
            // 1602/1223 are "the user cancelled"; 3010 is "done, needs a reboot".
            var ok = exit is 0 or 3010;
            var message = exit switch
            {
                0 => "Uninstalled.",
                3010 => "Uninstalled - a reboot is needed to finish.",
                1602 or 1223 => "Cancelled.",
                _ => $"The uninstaller exited with code {exit}.",
            };
            Finish(row, ok, message);
            StatusMessage = $"{row.Name}: {message}";
        }
        catch (Exception ex)
        {
            row.Status = ex.Message;
            AppendLog($"Uninstall {row.Name} failed: {ex.Message}");
        }
        finally
        {
            row.Busy = false;
        }
    }

    /// <summary>A gone app shouldn't linger in the list; a failed one keeps its message.</summary>
    private void Finish(InstalledAppRow row, bool success, string message)
    {
        if (success) Installed.Remove(row);
        else row.Status = string.IsNullOrWhiteSpace(message) ? "Uninstall failed." : message;
    }
}
