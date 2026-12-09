using Avalonia.Controls;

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
}
