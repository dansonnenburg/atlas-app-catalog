using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Winstall.Models;

namespace Atlas;

/// <summary>One app tile: wraps a <see cref="PackageSearchResult"/> and tracks whether it's installed
/// on this device and whether a newer version is available (both live, from one `winget list` +
/// `winget upgrade`). Install / Update / Uninstall delegate to the owning
/// <see cref="AppCatalogViewModel"/>, which queues them on the shared <see cref="InstallQueue"/>.
/// A tile is "busy" only while its own <see cref="CurrentOperation"/> is in flight, so one app
/// installing never disables the rest of the catalog.</summary>
public partial class AppTileViewModel : ObservableObject
{
    private readonly IAppTileHost _owner;

    /// <summary>The catalog entry for this id, when the app is one of ours. A live-search hit for a
    /// catalog app matches too, so it picks up the curated category and vendor rather than showing
    /// whatever the package manager happened to report.</summary>
    private readonly CuratedApp? _curated;

    public AppTileViewModel(PackageSearchResult package, IAppTileHost owner)
    {
        Package = package;
        _owner = owner;
        _curated = CuratedAppCatalog.ByWingetId(package.Id);
    }

    public PackageSearchResult Package { get; }

    public string Id => Package.Id;
    public string Name => Package.Name;
    public string Glyph => Package.Glyph;
    public string Source => Package.Source;

    /// <summary>The explorer's sub-label: the curated category when this is a catalog app, otherwise
    /// whatever the package manager reported as the publisher.</summary>
    public string Category =>
        !string.IsNullOrWhiteSpace(_curated?.Category) ? _curated!.Category : Package.Publisher ?? "";

    /// <summary>Who makes the app. Prefers the catalog's vendor over the package manager's, which is
    /// often blank for a winget search hit.</summary>
    public string Vendor =>
        !string.IsNullOrWhiteSpace(_curated?.Vendor) ? _curated!.Vendor : Package.Publisher ?? "";

    public bool HasVendor => !string.IsNullOrWhiteSpace(Vendor);

    /// <summary>The app's home page, when the catalog records one.</summary>
    public string AboutUrl => _curated?.AboutUrl ?? "";

    public bool HasAboutUrl => !string.IsNullOrWhiteSpace(AboutUrl);
    public string SourceLabel => Source switch
    {
        "msstore" => "Microsoft Store",
        "winget" => "winget",
        "chocolatey" => "Chocolatey",
        "brew" => "Homebrew",
        "apt" => "APT",
        _ => Source,
    };

    /// <summary>The bundled official icon for this app, or <c>null</c> when it ships none (the view
    /// then shows <see cref="Glyph"/>). Resolved once per id via <see cref="AppIcons"/>.</summary>
    public Bitmap? Icon => AppIcons.ForId(Id);
    public bool HasIcon => Icon != null;

    /// <summary>A catalog app with no bundled art falls back to its hand-picked emoji glyph.</summary>
    public bool ShowGlyph => Icon == null && _curated is not null;

    /// <summary>An app that is not in the catalog - detected on this machine, or a live search hit -
    /// has neither bundled art nor a chosen glyph, so it gets its initials instead. Better than the
    /// generic package emoji every such app would otherwise share: a monogram is at least different
    /// per app, which is what makes a list scannable.</summary>
    public bool ShowMonogram => Icon == null && _curated is null;

    public string Monogram => DetectedAppClassifier.Monogram(Name);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(CanInstall))]
    [NotifyPropertyChangedFor(nameof(CanUninstall))]
    [NotifyPropertyChangedFor(nameof(CanUpdate))]
    [NotifyPropertyChangedFor(nameof(ShowInstall))]
    [NotifyPropertyChangedFor(nameof(ShowUninstall))]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    [NotifyCanExecuteChangedFor(nameof(UninstallCommand))]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    private bool isInstalled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private string installedVersion = "";

    /// <summary>A newer version is available (from `winget upgrade`). Only meaningful when installed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(CanUpdate))]
    [NotifyPropertyChangedFor(nameof(ShowUninstall))]
    [NotifyPropertyChangedFor(nameof(ShowUpdate))]
    [NotifyPropertyChangedFor(nameof(NeedsUpdate))]
    [NotifyPropertyChangedFor(nameof(IsHeldUpdate))]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    private bool updateAvailable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private string availableVersion = "";

    /// <summary>This app is held at its installed version: no automatic path will update it, but
    /// it still badges and its own Update button still works. Deliberately does NOT suppress
    /// <see cref="UpdateAvailable"/> - seeing the update you are choosing not to take is the point.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(PinLabel))]
    [NotifyPropertyChangedFor(nameof(NeedsUpdate))]
    [NotifyPropertyChangedFor(nameof(IsHeldUpdate))]
    private bool isPinned;

    /// <summary>This app is installed for all users, so updating it needs administrator rights that
    /// Atlas does not have. Set during detection, not guessed at click time, so the row can say so
    /// before you try - an attempt would download the installer, run it, and come back with an opaque
    /// winget code that never mentions elevation.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(NeedsUpdate))]
    private bool needsAdminToUpdate;

    /// <summary>Installed for all users (or managed by Chocolatey), so changing it needs administrator
    /// rights. Not a blocker any more - since 1.8.0 Atlas routes these through the elevated pass (the
    /// automatic-update task, or one UAC prompt) instead of refusing them - but it decides WHICH pass,
    /// because the other half of the catalog, apps installed just for this user, must never be run
    /// elevated (winget 0x8A15007D).</summary>
    public bool IsMachineScope { get; set; }

    /// <summary>Menu/button text for the pin toggle.</summary>
    public string PinLabel => IsPinned ? "Unhold (allow auto-update)" : "Hold at this version";

    /// <summary>An update is waiting AND automation will take it: the "act on this" state, drawn
    /// amber. Split from <see cref="IsHeldUpdate"/> so a version-locked app never wears the colour
    /// that means "you still have work to do here".</summary>
    public bool NeedsUpdate => UpdateAvailable && !IsPinned && !NeedsAdminToUpdate;

    /// <summary>An update is waiting but the app is held at its version: drawn in muted slate, so it
    /// reads as a deliberate choice rather than an outstanding task.</summary>
    public bool IsHeldUpdate => UpdateAvailable && IsPinned;

    /// <summary>Ticked in multi-select mode; "Install selected" installs every selected app that
    /// isn't already installed. Change notifies the owner to recompute the selection count.</summary>
    [ObservableProperty]
    private bool isSelected;

    partial void OnIsSelectedChanged(bool value) => _owner.OnTileSelectionChanged();

    private AppOperation? _currentOperation;

    /// <summary>The queued install/update/uninstall for this app, while one is in flight. Cleared
    /// when it reaches a terminal state, so the tile goes back to showing its install state.</summary>
    public AppOperation? CurrentOperation
    {
        get => _currentOperation;
        private set
        {
            if (ReferenceEquals(_currentOperation, value)) return;
            if (_currentOperation is not null) _currentOperation.PropertyChanged -= OnOperationChanged;
            _currentOperation = value;
            if (_currentOperation is not null) _currentOperation.PropertyChanged += OnOperationChanged;
            OnPropertyChanged();
            RefreshOperationState();
        }
    }

    /// <summary>Hand this tile the op the queue is about to run.</summary>
    public void AttachOperation(AppOperation op) => CurrentOperation = op;

    private void OnOperationChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The op reports its own progress; drop it once finished so the tile stops looking busy.
        if (_currentOperation?.IsFinished == true) CurrentOperation = null;
        else RefreshOperationState();
    }

    private void RefreshOperationState()
    {
        OnPropertyChanged(nameof(Busy));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(ShowInstall));
        OnPropertyChanged(nameof(ShowUpdate));
        OnPropertyChanged(nameof(ShowUninstall));
        OnPropertyChanged(nameof(ShowCancel));
        RefreshEnabled();
        CancelCommand.NotifyCanExecuteChanged();
    }

    /// <summary>True while this app has an operation queued or running.</summary>
    public bool Busy => _currentOperation?.IsActive == true;

    public bool CanInstall => !IsInstalled && !Busy;
    public bool CanUninstall => IsInstalled && !Busy;
    public bool CanUpdate => IsInstalled && UpdateAvailable && !Busy;
    public bool CanCancel => _currentOperation?.CanCancel == true;

    // While an op is in flight the tile offers Cancel in place of its normal action, so the primary
    // button is never a no-op the user has to guess about.

    public bool ShowInstall => !IsInstalled && !Busy;

    public bool ShowUpdate => UpdateAvailable && !Busy;

    /// <summary>Show the Uninstall button only when there's no Update to offer in its place (the tile
    /// shows one primary action for an installed app: Update when behind, else Uninstall).</summary>
    public bool ShowUninstall => IsInstalled && !UpdateAvailable && !Busy;

    public bool ShowCancel => Busy;

    public string StatusText =>
        _currentOperation is { IsActive: true } op ? op.StatusLabel
        // Held reads differently from Update on purpose: the update is real and visible, but
        // nothing automatic will take it, and the tile should say which of those two it is.
        : UpdateAvailable && IsPinned ? $"Held · {VersionArrow}"
        // Says what is in the way instead of offering an update that cannot land.
        : UpdateAvailable && NeedsAdminToUpdate ? $"Needs admin · {VersionArrow}"
        : UpdateAvailable ? $"Update · {VersionArrow}"
        : IsPinned && IsInstalled ? $"Held · {InstalledVersion}"
        : IsInstalled ? (string.IsNullOrWhiteSpace(InstalledVersion) ? "Installed" : $"Installed · {InstalledVersion}")
        : Source == "msstore" ? "MS Store" : "Available";

    private string VersionArrow =>
        string.IsNullOrWhiteSpace(InstalledVersion) || string.IsNullOrWhiteSpace(AvailableVersion)
            ? (string.IsNullOrWhiteSpace(AvailableVersion) ? "available" : AvailableVersion)
            : $"{InstalledVersion} → {AvailableVersion}";

    public void SetInstalled(bool installed, string version)
    {
        InstalledVersion = installed ? version : "";
        IsInstalled = installed;
        if (!installed) SetUpdate(false, ""); // can't be "outdated" if it isn't installed
    }

    /// <summary>Flag (or clear) that a newer version is available for this app.</summary>
    public void SetUpdate(bool available, string availableVersion)
    {
        AvailableVersion = available ? availableVersion : "";
        UpdateAvailable = available;
    }

    /// <summary>Re-evaluate the action buttons after install state or the current op changed.</summary>
    public void RefreshEnabled()
    {
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(CanUninstall));
        OnPropertyChanged(nameof(CanUpdate));
        InstallCommand.NotifyCanExecuteChanged();
        UninstallCommand.NotifyCanExecuteChanged();
        UpdateCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private Task Install() => _owner.InstallAsync(this);

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private Task Update() => _owner.UpdateAsync(this);

    [RelayCommand(CanExecute = nameof(CanUninstall))]
    private Task Uninstall() => _owner.UninstallAsync(this);

    /// <summary>Always available, including while an op is in flight: holding an app is a policy
    /// change, not an operation on it.</summary>
    [RelayCommand]
    private void TogglePin() => _owner.TogglePin(this);

    /// <summary>Cancel just this app's queued or running operation; the rest of the batch continues.</summary>
    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _currentOperation?.Cancel();
}
