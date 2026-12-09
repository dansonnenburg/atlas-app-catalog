namespace Atlas;

/// <summary>The three browse surfaces the main window can show.</summary>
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
