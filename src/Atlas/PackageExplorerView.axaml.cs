using Avalonia.Controls;
using Avalonia.Input;

namespace Atlas;

/// <summary>The package explorer surface: a category rail, an app list, and a detail pane. Binds to
/// the shared <see cref="AppCatalogViewModel"/> (inherited DataContext) so install/update/uninstall
/// reuse the exact same engine and status line as the classic grid.</summary>
public partial class PackageExplorerView : UserControl
{
    public PackageExplorerView()
    {
        InitializeComponent();
    }

    /// <summary>Double-click either column handle to put every pane back to its shipped size - the
    /// same gesture as the log splitter, since a user who has dragged one pane into a corner should
    /// not have to work out which handle resets it.</summary>
    private void OnSplitterDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is AppCatalogViewModel catalog)
        {
            catalog.ResetPaneSizesCommand.Execute(null);
            e.Handled = true;
        }
    }
}
