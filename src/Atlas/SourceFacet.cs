using CommunityToolkit.Mvvm.ComponentModel;

namespace Atlas;

/// <summary>One togglable package-manager facet in the explorer (winget / Microsoft Store /
/// Chocolatey / Homebrew / APT). Only managers actually installed on this device become facets;
/// ticking a subset scopes the live search to those managers. Toggling notifies the owner so it can
/// re-run or re-filter.</summary>
public partial class SourceFacet : ObservableObject
{
    private readonly AppCatalogViewModel _owner;

    public SourceFacet(string id, string displayName, AppCatalogViewModel owner)
    {
        Id = id;
        DisplayName = displayName;
        _owner = owner;
    }

    public string Id { get; }
    public string DisplayName { get; }

    [ObservableProperty] private bool enabled = true;

    partial void OnEnabledChanged(bool value) => _owner.OnSourceFacetToggled();
}
