using Avalonia.Controls;

namespace Atlas;

/// <summary>The installed-apps surface: everything Windows reports as installed, with search, sort
/// and uninstall. Binds to the shared <see cref="AppCatalogViewModel"/>'s
/// <see cref="AppCatalogViewModel.Installed"/> so uninstalls share the queue and the log pane.</summary>
public partial class InstalledAppsView : UserControl
{
    public InstalledAppsView()
    {
        InitializeComponent();
    }
}
