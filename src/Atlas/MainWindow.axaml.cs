using Avalonia.Controls;
using Avalonia.Input;

namespace Atlas;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    /// <summary>Double-click any drag handle to put every pane back to its shipped size.
    ///
    /// Wired in code-behind rather than as a command binding because <c>DoubleTapped</c> is an event,
    /// not a command, and this is the conventional escape hatch: once a pane has been dragged to its
    /// minimum there is no edge left to grab, so without a reset the layout is a one-way door.</summary>
    private void OnSplitterDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is AppCatalogViewModel catalog)
        {
            catalog.ResetPaneSizesCommand.Execute(null);
            e.Handled = true;
        }
    }
}
