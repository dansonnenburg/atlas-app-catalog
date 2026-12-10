using Atlas;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace Atlas.Tests;

/// <summary>Draggable pane sizes: the log pane, and the explorer's category rail and detail pane.
///
/// The load-bearing detail is that Avalonia's GridSplitter writes the dragged size straight onto the
/// RowDefinition / ColumnDefinition it sits between. A OneWay binding there would appear to work on
/// screen and silently never reach the view model or the settings file, so the tests below assert the
/// definition and the view model agree after a real layout pass - not just that the properties
/// exist.</summary>
public class PaneSizeSettingsTests
{
    /// <summary>Defaults are the sizes these panes shipped with, so a fresh profile looks exactly as
    /// it did before the feature existed.</summary>
    [Fact]
    public void A_fresh_profile_uses_the_shipped_sizes()
    {
        var s = new AppCatalogSettings();

        Assert.Equal(150, s.EffectiveLogPaneHeight);
        Assert.Equal(210, s.EffectiveExplorerRailWidth);
        Assert.Equal(320, s.EffectiveExplorerDetailWidth);
    }

    /// <summary>A size is only meaningful in the window it was dragged in. A 1600px rail saved on a
    /// wide monitor would swallow a laptop screen with no handle left on screen to drag back, so an
    /// out-of-band size falls back to the default instead of being trusted.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-200)]
    [InlineData(4)]
    [InlineData(5000)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void An_unusable_saved_size_falls_back_to_the_default(double saved)
    {
        var s = new AppCatalogSettings
        {
            LogPaneHeight = saved,
            ExplorerRailWidth = saved,
            ExplorerDetailWidth = saved,
        };

        Assert.Equal(AppCatalogSettings.DefaultLogPaneHeight, s.EffectiveLogPaneHeight);
        Assert.Equal(AppCatalogSettings.DefaultExplorerRailWidth, s.EffectiveExplorerRailWidth);
        Assert.Equal(AppCatalogSettings.DefaultExplorerDetailWidth, s.EffectiveExplorerDetailWidth);
    }

    /// <summary>A size inside the band is kept verbatim - the clamp must not quietly round or
    /// normalise what the user dragged.</summary>
    [Fact]
    public void A_usable_saved_size_is_kept_exactly()
    {
        var s = new AppCatalogSettings
        {
            LogPaneHeight = 420,
            ExplorerRailWidth = 275,
            ExplorerDetailWidth = 505,
        };

        Assert.Equal(420, s.EffectiveLogPaneHeight);
        Assert.Equal(275, s.EffectiveExplorerRailWidth);
        Assert.Equal(505, s.EffectiveExplorerDetailWidth);
    }
}

public class PaneSizeViewModelTests
{
    /// <summary>The log row collapses to zero while the log is hidden. Without this the row keeps its
    /// dragged height and leaves a blank band above the status bar - the log pane looks closed but
    /// still takes up the space.</summary>
    [AvaloniaFact]
    public void A_hidden_log_takes_no_space_and_a_shown_one_regains_its_height()
    {
        var catalog = new AppCatalogViewModel { ShowLog = false };

        Assert.Equal(0, catalog.LogRowHeight.Value);

        catalog.ShowLog = true;

        Assert.True(catalog.LogRowHeight.Value > 0);
    }

    /// <summary>A size arriving while the log is hidden came from layout, not from a drag - the handle
    /// is hidden too. Persisting it would overwrite the real height with 0 and the pane would reopen
    /// collapsed.</summary>
    [AvaloniaFact]
    public void Resizing_a_hidden_log_is_ignored()
    {
        var catalog = new AppCatalogViewModel { ShowLog = true };
        catalog.LogRowHeight = new GridLength(300);
        catalog.ShowLog = false;

        catalog.LogRowHeight = new GridLength(0);
        catalog.ShowLog = true;

        Assert.Equal(300, catalog.LogRowHeight.Value);
    }

    /// <summary>Auto and star are not pixel sizes; writing one through would store 0 or 1 as a pixel
    /// height and collapse the pane.</summary>
    [AvaloniaFact]
    public void A_non_pixel_size_is_rejected()
    {
        var catalog = new AppCatalogViewModel { ShowLog = true };
        catalog.LogRowHeight = new GridLength(250);

        catalog.LogRowHeight = GridLength.Auto;
        catalog.ExplorerRailWidth = new GridLength(1, GridUnitType.Star);

        Assert.Equal(250, catalog.LogRowHeight.Value);
        Assert.Equal(AppCatalogSettings.DefaultExplorerRailWidth, catalog.ExplorerRailWidth.Value);
    }

    /// <summary>Double-clicking a handle is the only way back once a pane is dragged to its minimum,
    /// so reset has to restore every pane, not just the one that was clicked.</summary>
    [AvaloniaFact]
    public void Reset_restores_every_pane_at_once()
    {
        var catalog = new AppCatalogViewModel { ShowLog = true };
        catalog.LogRowHeight = new GridLength(600);
        catalog.ExplorerRailWidth = new GridLength(400);
        catalog.ExplorerDetailWidth = new GridLength(700);

        catalog.ResetPaneSizesCommand.Execute(null);

        Assert.Equal(AppCatalogSettings.DefaultLogPaneHeight, catalog.LogRowHeight.Value);
        Assert.Equal(AppCatalogSettings.DefaultExplorerRailWidth, catalog.ExplorerRailWidth.Value);
        Assert.Equal(AppCatalogSettings.DefaultExplorerDetailWidth, catalog.ExplorerDetailWidth.Value);
    }
}

public class PaneSplitterLayoutTests
{
    private static Window Host(Control content, object dataContext)
    {
        var window = new Window { DataContext = dataContext, Content = content, Width = 1200, Height = 800 };
        window.Show();
        window.Measure(new Size(1200, 800));
        window.Arrange(new Rect(0, 0, 1200, 800));
        return window;
    }

    /// <summary>Every handle has to exist and be reachable. A GridSplitter in a column the XAML never
    /// declared lays out at zero width and cannot be grabbed, which is indistinguishable from the
    /// feature not shipping.</summary>
    [AvaloniaFact]
    public void All_three_drag_handles_are_present_and_grabbable()
    {
        var catalog = new AppCatalogViewModel { ShowLog = true };
        var window = new MainWindow { DataContext = catalog, Width = 1200, Height = 800 };
        window.Show();
        window.Measure(new Size(1200, 800));
        window.Arrange(new Rect(0, 0, 1200, 800));

        var log = window.FindControl<GridSplitter>("LogSplitter");
        Assert.NotNull(log);
        Assert.True(log!.Bounds.Height >= 4, $"log handle was {log.Bounds.Height}px tall");

        var explorer = new PackageExplorerView();
        var host = Host(explorer, catalog);

        foreach (var name in new[] { "RailSplitter", "DetailSplitter" })
        {
            var s = explorer.FindControl<GridSplitter>(name);
            Assert.NotNull(s);
            Assert.True(s!.Bounds.Width >= 4, $"{name} was {s.Bounds.Width}px wide");
        }

        host.Close();
        window.Close();
    }

    /// <summary>The binding has to be live in both directions. Writing the view model moves the real
    /// column, and that is the half a OneWay binding gets right; the next test covers the half it does
    /// not.</summary>
    [AvaloniaFact]
    public void The_view_model_drives_the_real_columns()
    {
        var catalog = new AppCatalogViewModel();
        var explorer = new PackageExplorerView();
        var window = Host(explorer, catalog);

        catalog.ExplorerRailWidth = new GridLength(305);
        catalog.ExplorerDetailWidth = new GridLength(410);
        explorer.Measure(new Size(1200, 800));
        explorer.Arrange(new Rect(0, 0, 1200, 800));

        var grid = Assert.IsType<Grid>(explorer.Content);
        Assert.Equal(305, grid.ColumnDefinitions[0].Width.Value);
        Assert.Equal(410, grid.ColumnDefinitions[4].Width.Value);

        window.Close();
    }

    /// <summary>The half that silently breaks: a drag writes onto the ColumnDefinition, and only a
    /// TwoWay binding carries that back to the view model and the settings file. With OneWay the pane
    /// resizes on screen and the size is lost on restart, with nothing to show it went wrong.</summary>
    [AvaloniaFact]
    public void A_dragged_column_reaches_the_view_model()
    {
        var catalog = new AppCatalogViewModel();
        var explorer = new PackageExplorerView();
        var window = Host(explorer, catalog);

        var grid = Assert.IsType<Grid>(explorer.Content);

        // What GridSplitter itself does at the end of a drag.
        grid.ColumnDefinitions[0].Width = new GridLength(290);
        grid.ColumnDefinitions[4].Width = new GridLength(450);

        Assert.Equal(290, catalog.ExplorerRailWidth.Value);
        Assert.Equal(450, catalog.ExplorerDetailWidth.Value);

        window.Close();
    }

    /// <summary>Same contract for the log row, which lives in MainWindow rather than the explorer.</summary>
    [AvaloniaFact]
    public void A_dragged_log_row_reaches_the_view_model()
    {
        var catalog = new AppCatalogViewModel { ShowLog = true };
        var window = new MainWindow { DataContext = catalog, Width = 1200, Height = 800 };
        window.Show();
        window.Measure(new Size(1200, 800));
        window.Arrange(new Rect(0, 0, 1200, 800));

        var grid = window.FindControl<Grid>("ContentAndLog");
        Assert.NotNull(grid);

        grid!.RowDefinitions[2].Height = new GridLength(260);

        Assert.Equal(260, catalog.LogRowHeight.Value);

        window.Close();
    }
}
