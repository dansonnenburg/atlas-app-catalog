using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Xunit;

namespace Atlas.Tests;

/// <summary>Builds, lays out and renders each surface with no display attached.
///
/// Avalonia's XAML compiler and compiled bindings already reject malformed markup and bad binding
/// paths at build time, so this is not about those. What it covers is everything that only happens
/// when a control is really instantiated: item templates built per row, a layout pass that throws,
/// a converter or getter that blows up on real data. For a surface the user has to click to reach,
/// the alternative is that the first person to exercise it is the user.</summary>
public class ViewSmokeTests
{
    private static Window Host(Control content, object dataContext)
    {
        var window = new Window { DataContext = dataContext, Content = content, Width = 1200, Height = 800 };
        window.Show();
        // Force a layout + render pass, so templates and item containers are actually built.
        window.Measure(new Size(1200, 800));
        window.Arrange(new Rect(0, 0, 1200, 800));
        return window;
    }

    [AvaloniaFact]
    public void The_main_window_builds_and_renders()
    {
        var window = new MainWindow { DataContext = new AppCatalogViewModel() };
        window.Show();
        window.Measure(new Size(1200, 800));
        window.Arrange(new Rect(0, 0, 1200, 800));

        Assert.NotNull(window.Content);
        window.Close();
    }

    [AvaloniaFact]
    public void The_explorer_surface_renders()
    {
        var window = Host(new PackageExplorerView(), new AppCatalogViewModel());
        window.Close();
    }

    /// <summary>With rows, so the item template itself is exercised rather than just the empty
    /// state - the template is where the per-row bindings and the Remove button live.</summary>
    [AvaloniaFact]
    public async Task The_installed_surface_renders_with_rows()
    {
        var catalog = new AppCatalogViewModel();
        var window = Host(new InstalledAppsView(), catalog);

        await catalog.Installed.RefreshAsync();
        window.Measure(new Size(1200, 800));
        window.Arrange(new Rect(0, 0, 1200, 800));

        window.Close();
    }

    [AvaloniaFact]
    public void The_settings_surface_renders_with_an_exclusion_listed()
    {
        var catalog = new AppCatalogViewModel();
        catalog.ShowSettingsPageCommand.Execute(null);
        catalog.SettingsPage.NewExclusion = "Mozilla.Firefox@128.0";

        var window = Host(new SettingsView(), catalog);

        Assert.True(catalog.SettingsMode);
        window.Close();
    }

    /// <summary>Each switch must actually land on its own surface and turn the others off, since the
    /// three IsVisible flags are what the window binds.</summary>
    [AvaloniaFact]
    public void Switching_surfaces_shows_exactly_one()
    {
        var catalog = new AppCatalogViewModel();

        catalog.ShowGridCommand.Execute(null);
        Assert.True(catalog.GridMode);
        Assert.False(catalog.ExplorerMode || catalog.InstalledMode || catalog.SettingsMode);

        catalog.ShowSettingsPageCommand.Execute(null);
        Assert.True(catalog.SettingsMode);
        Assert.False(catalog.ExplorerMode || catalog.GridMode || catalog.InstalledMode);

        catalog.ShowExplorerCommand.Execute(null);
        Assert.True(catalog.ExplorerMode);
        Assert.False(catalog.GridMode || catalog.InstalledMode || catalog.SettingsMode);
    }
}
