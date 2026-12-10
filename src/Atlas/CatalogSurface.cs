namespace Atlas;

/// <summary>The surfaces the main window can show: three browse views plus settings.
///
/// Settings being a surface rather than a dialog is why it needs an explicit way back - see
/// <c>AppCatalogViewModel.CloseSettings</c>, which returns to whichever surface opened it.</summary>
public enum CatalogSurface
{
    /// <summary>Category rail + app list + detail pane (the default).</summary>
    Explorer,

    /// <summary>The classic tile grid, grouped by category.</summary>
    Grid,

    /// <summary>Everything Windows reports as installed, catalog or not.</summary>
    Installed,

    /// <summary>Schedule, notifications, tray, catalog, log and per-app exclusions.</summary>
    Settings,
}
