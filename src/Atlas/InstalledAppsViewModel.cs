using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Atlas;

/// <summary>What the installed-apps list is sorted by.</summary>
public enum InstalledSort { Name, Publisher, Size, InstallDate }

/// <summary>One entry of the sort picker.</summary>
public sealed record SortOption(string Label, InstalledSort Value);

/// <summary>The owner that actually performs an uninstall, so the list itself stays free of engine
/// and queue dependencies (and testable without either).</summary>
public interface IInstalledAppsHost
{
    /// <summary>Uninstall one row's app. The host owns status reporting via the row.</summary>
    Task UninstallAsync(InstalledAppRow row);
}

/// <summary>One row of the installed-apps list.</summary>
public partial class InstalledAppRow : ObservableObject
{
    private readonly IInstalledAppsHost _host;

    public InstalledAppRow(InstalledApp app, IInstalledAppsHost host)
    {
        App = app;
        _host = host;
    }

    public InstalledApp App { get; }

    public string Name => App.DisplayName;
    public string Version => App.Version;
    public string Publisher => App.Publisher;
    public string SizeLabel => App.SizeLabel;
    public string InstallDateLabel => App.InstallDate?.ToString("yyyy-MM-dd") ?? "";
    public string ScopeLabel => App.Scope == InstallScope.User ? "This user" : "All users";
    public string Location => App.InstallLocation;

    /// <summary>True when this app is one of the catalog's, which means its uninstall goes through
    /// the package manager (and its updates show up on the catalog surfaces).</summary>
    public bool IsManaged => App.IsManagedByAtlas;

    public string SubLabel
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Publisher)) parts.Add(Publisher);
            if (!string.IsNullOrWhiteSpace(Version)) parts.Add(Version);
            if (!string.IsNullOrWhiteSpace(SizeLabel)) parts.Add(SizeLabel);
            return string.Join("  ·  ", parts);
        }
    }

    /// <summary>Checked for a multi-select uninstall. The list watches this to keep its count.</summary>
    [ObservableProperty]
    private bool isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUninstall))]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    [NotifyCanExecuteChangedFor(nameof(UninstallCommand))]
    private bool busy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string status = "";

    public bool HasStatus => !string.IsNullOrWhiteSpace(Status);

    /// <summary>Some entries register no usable uninstall command at all (store apps, stubs, and
    /// msiexec lines with no product code). Showing a button that cannot work would be a lie.</summary>
    public bool CanUninstall => App.CanUninstall && !Busy;

    [RelayCommand(CanExecute = nameof(CanUninstall))]
    private Task Uninstall() => _host.UninstallAsync(this);
}

/// <summary>Everything Windows reports as installed, searchable and sortable, with uninstall.
///
/// This is the surface for software outside the curated catalog: the catalog views can only ever
/// show the apps Atlas knows about, so without this there is no way to see — or remove — the rest.
/// Rows that do match the catalog are flagged, because those uninstall through their package
/// manager rather than through the registered uninstall string.</summary>
public partial class InstalledAppsViewModel : ObservableObject
{
    private readonly IInstalledAppsHost _host;
    private readonly Func<CancellationToken, Task<IReadOnlyList<InstalledApp>>> _inventory;
    private IReadOnlyList<InstalledApp> _all = Array.Empty<InstalledApp>();

    public InstalledAppsViewModel(
        IInstalledAppsHost host,
        Func<CancellationToken, Task<IReadOnlyList<InstalledApp>>>? inventory = null)
    {
        _host = host;
        _inventory = inventory ?? InstalledAppsInventory.GetAllAsync;
        SelectedSortOption = SortOptions[0];
    }

    public ObservableCollection<InstalledAppRow> Rows { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private bool loading;

    [ObservableProperty] private string statusMessage = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private int rowCount;

    public bool IsEmpty => !Loading && RowCount == 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(UninstallSelectedLabel))]
    [NotifyCanExecuteChangedFor(nameof(UninstallSelectedCommand))]
    private int selectedCount;

    public bool HasSelection => SelectedCount > 0;
    public bool CanUninstallSelected => SelectedCount > 0;
    public string UninstallSelectedLabel => $"Uninstall selected ({SelectedCount})";

    /// <summary>Free-text filter over name and publisher.</summary>
    [ObservableProperty] private string query = "";

    [ObservableProperty] private InstalledSort sort = InstalledSort.Name;

    /// <summary>The sort picker's items. A labelled wrapper rather than the bare enum so the UI can
    /// say "Install date" instead of "InstallDate".</summary>
    public IReadOnlyList<SortOption> SortOptions { get; } = new[]
    {
        new SortOption("Name", InstalledSort.Name),
        new SortOption("Publisher", InstalledSort.Publisher),
        new SortOption("Size (largest first)", InstalledSort.Size),
        new SortOption("Install date (newest first)", InstalledSort.InstallDate),
    };

    [ObservableProperty] private SortOption? selectedSortOption;

    partial void OnSelectedSortOptionChanged(SortOption? value)
    {
        if (value is not null) Sort = value.Value;
    }

    /// <summary>Show only the apps the catalog manages.</summary>
    [ObservableProperty] private bool managedOnly;

    partial void OnQueryChanged(string value) => Rebuild();
    partial void OnSortChanged(InstalledSort value) => Rebuild();
    partial void OnManagedOnlyChanged(bool value) => Rebuild();

    /// <summary>Loaded at least once, so switching to the surface doesn't re-scan every time.</summary>
    public bool Loaded { get; private set; }

    /// <summary>Scan the machine. Safe to call repeatedly; the previous result is replaced wholesale.</summary>
    [RelayCommand]
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (Loading) return;
        Loading = true;
        StatusMessage = "Reading installed software…";
        try
        {
            _all = await _inventory(ct);
            Loaded = true;
            Rebuild();
            StatusMessage = $"{_all.Count} installed apps.";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Scan cancelled.";
        }
        catch (Exception ex)
        {
            _all = Array.Empty<InstalledApp>();
            Rebuild();
            StatusMessage = $"Couldn't read installed software: {ex.Message}";
        }
        finally
        {
            Loading = false;
        }
    }

    /// <summary>Load once, the first time the surface is shown.</summary>
    public Task EnsureLoadedAsync() => Loaded || Loading ? Task.CompletedTask : RefreshAsync();

    /// <summary>Drop one app from the list after it has been uninstalled, without a full re-scan.</summary>
    public void Remove(InstalledAppRow row)
    {
        _all = _all.Where(a => !ReferenceEquals(a, row.App)).ToList();
        Rows.Remove(row);
        RowCount = Rows.Count;
        RecountSelection();
    }

    public IReadOnlyList<InstalledAppRow> SelectedRows => Rows.Where(r => r.IsSelected).ToList();

    [RelayCommand(CanExecute = nameof(CanUninstallSelected))]
    private async Task UninstallSelected()
    {
        // Snapshot: the host mutates Rows as each uninstall finishes.
        foreach (var row in SelectedRows)
        {
            if (!row.CanUninstall) continue;
            await _host.UninstallAsync(row);
        }
        RecountSelection();
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var row in Rows) row.IsSelected = false;
        RecountSelection();
    }

    private void Rebuild()
    {
        foreach (var row in Rows) row.PropertyChanged -= OnRowChanged;
        Rows.Clear();
        foreach (var app in Filter(_all, Query, ManagedOnly, Sort))
        {
            var row = new InstalledAppRow(app, _host);
            row.PropertyChanged += OnRowChanged;
            Rows.Add(row);
        }
        RowCount = Rows.Count;
        RecountSelection();
    }

    private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InstalledAppRow.IsSelected)) RecountSelection();
    }

    private void RecountSelection() => SelectedCount = Rows.Count(r => r.IsSelected);

    /// <summary>Pure filter + sort, so the list's behaviour is testable without a registry.
    /// Sorts that can be absent (size, install date) put the unknowns last rather than first,
    /// which is what you want when you sort by "biggest" or "newest".</summary>
    internal static IReadOnlyList<InstalledApp> Filter(
        IEnumerable<InstalledApp> apps, string? query, bool managedOnly, InstalledSort sort)
    {
        var filtered = apps.Where(a => !managedOnly || a.IsManagedByAtlas);

        if (!string.IsNullOrWhiteSpace(query))
        {
            var q = query.Trim();
            filtered = filtered.Where(a =>
                a.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                a.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        return sort switch
        {
            InstalledSort.Size => filtered.OrderByDescending(a => a.EstimatedSizeKb)
                                          .ThenBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                                          .ToList(),
            InstalledSort.InstallDate => filtered.OrderByDescending(a => a.InstallDate ?? DateTime.MinValue)
                                                 .ThenBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                                                 .ToList(),
            InstalledSort.Publisher => filtered.OrderBy(a => string.IsNullOrWhiteSpace(a.Publisher) ? "￿" : a.Publisher,
                                                        StringComparer.CurrentCultureIgnoreCase)
                                               .ThenBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                                               .ToList(),
            _ => filtered.OrderBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList(),
        };
    }
}
