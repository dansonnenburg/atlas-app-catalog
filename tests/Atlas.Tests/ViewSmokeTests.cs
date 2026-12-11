using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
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

    /// <summary>The tray checkboxes bind against SettingsPage, not the catalog, so a new one is
    /// easy to hang off the wrong DataContext - where it silently shows unchecked and never saves.
    /// Asserting the box reflects the setting proves it resolved.</summary>
    [AvaloniaFact]
    public void The_notification_area_checkbox_is_bound_to_the_setting()
    {
        var catalog = new AppCatalogViewModel();
        catalog.ShowSettingsPageCommand.Execute(null);
        catalog.SettingsPage.ShowTrayIcon = true;

        var window = Host(new SettingsView(), catalog);

        var box = window.GetLogicalDescendants()
                        .OfType<CheckBox>()
                        .FirstOrDefault(c => c.Content as string == "Show the Atlas icon in the notification area");

        Assert.NotNull(box);
        Assert.True(box!.IsChecked);

        catalog.SettingsPage.ShowTrayIcon = false;
        Assert.False(box.IsChecked);

        window.Close();
    }

    [AvaloniaFact]
    public void The_start_with_Windows_checkbox_is_bound_to_the_setting()
    {
        var catalog = new AppCatalogViewModel();
        catalog.ShowSettingsPageCommand.Execute(null);
        catalog.SettingsPage.StartWithWindows = true;

        var window = Host(new SettingsView(), catalog);

        var box = window.GetLogicalDescendants()
                        .OfType<CheckBox>()
                        .FirstOrDefault(c => c.Content as string == "Start Atlas when you sign in to Windows");

        Assert.NotNull(box);
        Assert.True(box!.IsChecked);

        catalog.SettingsPage.StartWithWindows = false;
        Assert.False(box.IsChecked);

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

    /// <summary>Leaving settings has to put you back where you were, not on a fixed default. Settings
    /// is a surface rather than a dialog, so "back" is the whole affordance - landing somewhere else
    /// is the bug this guards.</summary>
    [AvaloniaTheory]
    [InlineData(CatalogSurface.Explorer)]
    [InlineData(CatalogSurface.Grid)]
    public void Leaving_settings_returns_to_the_surface_it_was_opened_from(CatalogSurface from)
    {
        var catalog = new AppCatalogViewModel { Surface = from };

        catalog.ShowSettingsPageCommand.Execute(null);
        Assert.True(catalog.SettingsMode);

        catalog.CloseSettingsCommand.Execute(null);
        Assert.Equal(from, catalog.Surface);
    }

    /// <summary>Clicking the gear twice must not make settings its own way back. Without the re-entry
    /// guard the second click records Settings as the origin and the back button strands you there.</summary>
    [AvaloniaFact]
    public void Opening_settings_twice_still_returns_to_the_original_surface()
    {
        var catalog = new AppCatalogViewModel { Surface = CatalogSurface.Grid };

        catalog.ShowSettingsPageCommand.Execute(null);
        catalog.ShowSettingsPageCommand.Execute(null);
        catalog.CloseSettingsCommand.Execute(null);

        Assert.Equal(CatalogSurface.Grid, catalog.Surface);
    }

    /// <summary>The elevation banner is a one-off notice, not a nag. Whether it shows at all depends
    /// on this machine (is choco here, are we elevated), so assert the part that is ours: dismissing
    /// hides it, and it never shows once dismissed.</summary>
    [AvaloniaFact]
    public void Dismissing_the_elevation_notice_hides_it()
    {
        var catalog = new AppCatalogViewModel();

        catalog.DismissElevationNoticeCommand.Execute(null);

        Assert.True(catalog.ElevationNoticeDismissed);
        Assert.False(catalog.ShowElevationNotice);
    }

    /// <summary>The banner has to be a real docked row in the window, not something the XAML silently
    /// dropped - it is the only path to the elevated restart.</summary>
    [AvaloniaFact]
    public void The_window_carries_the_elevation_notice_row()
    {
        var window = new MainWindow { DataContext = new AppCatalogViewModel() };
        window.Show();
        window.Measure(new Size(1200, 800));
        window.Arrange(new Rect(0, 0, 1200, 800));

        Assert.NotNull(window.FindControl<Border>("ElevationNotice"));
        window.Close();
    }

    /// <summary>The gear is a toggle: in from a browse surface, back out from settings.</summary>
    [AvaloniaFact]
    public void The_settings_button_toggles_in_and_out()
    {
        var catalog = new AppCatalogViewModel { Surface = CatalogSurface.Installed };

        catalog.ToggleSettingsPageCommand.Execute(null);
        Assert.True(catalog.SettingsMode);

        catalog.ToggleSettingsPageCommand.Execute(null);
        Assert.Equal(CatalogSurface.Installed, catalog.Surface);
    }

    /// <summary>Escape is bound at the window, so it fires on every surface. CanExecute is what stops
    /// it doing anything outside settings - if that regressed, Escape would yank the user out of the
    /// view they are browsing.</summary>
    [AvaloniaFact]
    public void Closing_settings_is_not_executable_outside_settings()
    {
        var catalog = new AppCatalogViewModel { Surface = CatalogSurface.Explorer };
        Assert.False(catalog.CloseSettingsCommand.CanExecute(null));

        catalog.ShowSettingsPageCommand.Execute(null);
        Assert.True(catalog.CloseSettingsCommand.CanExecute(null));
    }
}
