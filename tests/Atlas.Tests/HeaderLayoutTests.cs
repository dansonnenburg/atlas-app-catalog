using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace Atlas.Tests;

/// <summary>The header must not let its controls draw on top of each other.
///
/// Reported from a screenshot: the search box sat over the "winget" source checkbox. The header is a
/// DockPanel, which hands its fill child whatever rectangle is left and does NOT clip it - so a fill
/// child with a MinWidth larger than the leftover space renders straight over the docked siblings.
/// Nothing throws, so no smoke test catches it; only the geometry shows it.</summary>
public class HeaderLayoutTests
{
    /// <summary>The window's own MinWidth (MainWindow.axaml). Below this the user cannot resize, so it
    /// is the worst case the layout actually has to survive. Keep the two in step.</summary>
    private const double MinWindowWidth = 1000;

    private static AppCatalogViewModel WithThreeSources()
    {
        var vm = new AppCatalogViewModel();
        // The facets are what make the header crowded, and they only show with more than one source.
        // Dan's box has these three, which is the configuration the overlap was reported on.
        vm.Sources.Add(new SourceFacet("winget", "winget", vm));
        vm.Sources.Add(new SourceFacet("msstore", "Microsoft Store", vm));
        vm.Sources.Add(new SourceFacet("choco", "Chocolatey", vm));
        return vm;
    }

    private static Rect In(Visual control, Visual root)
    {
        var origin = control.TranslatePoint(new Point(0, 0), root) ?? new Point();
        return new Rect(origin, control.Bounds.Size);
    }

    /// <summary>Lay the window's content out at an exact width and hand it back as the root.
    ///
    /// Measuring the WINDOW does not work: the headless surface is a fixed 1024px and ignores both
    /// Window.Width and the Measure constraint, so every width silently tested the same 1024 - the
    /// first version of this test "passed" three cases that were one case. Measuring the content
    /// control directly is what actually varies the width.</summary>
    private static Control LayOut(Window window, double width)
    {
        var root = (Control)window.Content!;
        root.InvalidateMeasure();
        root.Measure(new Size(width, 700));
        root.Arrange(new Rect(0, 0, width, 700));
        return root;
    }

    [AvaloniaTheory]
    [InlineData(MinWindowWidth)]   // the narrowest the window can be
    [InlineData(1120)]             // the default size
    [InlineData(1600)]             // comfortably wide
    public void The_search_box_never_overlaps_the_header_actions(double width)
    {
        var window = new MainWindow { DataContext = WithThreeSources() };
        window.Show();
        var root = LayOut(window, width);

        var search = window.FindControl<TextBox>("SearchBox");
        var actions = window.FindControl<StackPanel>("HeaderActions");
        Assert.NotNull(search);
        Assert.NotNull(actions);

        var searchBox = In(search!, root);
        var actionsBox = In(actions!, root);

        Assert.False(
            searchBox.Intersects(actionsBox),
            $"At {width}px the search box {searchBox} overlaps the header actions {actionsBox}.");

        // It also has to stay inside the window, or it is overlapping the edge instead.
        Assert.True(searchBox.Right <= width + 0.5,
            $"At {width}px the search box runs to {searchBox.Right}, past the window edge.");

        window.Close();
    }

    /// <summary>A search box squeezed to nothing is its own bug - the fix for the overlap must not be
    /// "let it collapse".</summary>
    [AvaloniaFact]
    public void The_search_box_stays_usable_at_the_minimum_width()
    {
        var window = new MainWindow { DataContext = WithThreeSources() };
        window.Show();
        LayOut(window, MinWindowWidth);

        var search = window.FindControl<TextBox>("SearchBox")!;
        Assert.True(search.Bounds.Width >= 120,
            $"The search box is only {search.Bounds.Width}px wide at {MinWindowWidth}px.");

        window.Close();
    }

    /// <summary>The clear button only exists once there is something to clear, so the crowded case is
    /// the one with text in the box - and it is the state nobody looks at when checking the layout.
    /// It lives in the TextBox's InnerRightContent precisely so it eats no header width, but that is
    /// an assumption about Avalonia's template, not a guarantee: assert it.</summary>
    [AvaloniaTheory]
    [InlineData(MinWindowWidth)]
    [InlineData(1120)]
    public void The_search_box_stays_usable_with_text_and_a_clear_button(double width)
    {
        var vm = WithThreeSources();
        vm.Query = "lightburn";

        var window = new MainWindow { DataContext = vm };
        window.Show();
        var root = LayOut(window, width);

        var search = window.FindControl<TextBox>("SearchBox")!;
        var actions = window.FindControl<StackPanel>("HeaderActions")!;

        Assert.False(In(search, root).Intersects(In(actions, root)),
            $"At {width}px, with the clear button showing, the search box overlaps the header actions.");
        Assert.True(search.Bounds.Width >= 120,
            $"With the clear button showing the search box is only {search.Bounds.Width}px at {width}px.");

        window.Close();
    }

    /// <summary>The toolbar row has the same shape of hazard as the header, and it bites in a state
    /// you only reach by clicking: tick an app and "Install selected (1)" + "Clear" appear, growing
    /// the left group across the buttons on the right. Reported from a screenshot showing "Update
    /// all" sitting on top of "Check now".
    ///
    /// Its fill child was a horizontal StackPanel, which measures children at infinite width and
    /// never shrinks; a DockPanel does not clip its fill child, so the overflow was painted over the
    /// docked siblings. It is a WrapPanel now, so the overflow moves to a second line.</summary>
    [AvaloniaTheory]
    [InlineData(MinWindowWidth)]
    [InlineData(1120)]
    [InlineData(1600)]
    public void The_toolbar_items_never_overlap_the_toolbar_actions_with_a_selection(double width)
    {
        var vm = WithThreeSources();
        vm.UpdateCount = 5;     // shows the badge and "Update all"
        vm.SelectedCount = 1;   // shows "Install selected (1)" and "Clear" - the reported state

        var window = new MainWindow { DataContext = vm };
        window.Show();
        var root = LayOut(window, width);

        var items = window.FindControl<Panel>("ToolbarItems");   // Panel, not WrapPanel: this tests behaviour, not which panel is used
        var actions = window.FindControl<StackPanel>("ToolbarActions");
        Assert.NotNull(items);
        Assert.NotNull(actions);

        var actionsBox = In(actions!, root);

        // Check the CHILDREN, not the panel. An overflowing panel's own Bounds are clipped to the
        // rectangle the DockPanel arranged it into, so comparing panel-to-panel passes happily while
        // the buttons inside it are drawn across the actions. The first version of this test did
        // exactly that and passed against the broken layout.
        var visible = items!.Children.OfType<Control>().Where(c => c.IsVisible).ToList();
        Assert.NotEmpty(visible);

        var dump = string.Join(" | ", visible.Select(c =>
            $"{c.GetType().Name}:{In(c, root)}/d={c.DesiredSize.Width:F0}"));

        foreach (var child in visible)
        {
            var box = In(child, root);
            Assert.False(
                box.Intersects(actionsBox),
                $"At {width}px a toolbar item {box} ({child.GetType().Name}) overlaps the toolbar " +
                $"actions {actionsBox}. Panel={In(items!, root)}. Children: {dump}");
        }
    }
}
