using Avalonia.Controls;

namespace Atlas;

/// <summary>The settings surface. Binds to the shared <see cref="AppCatalogViewModel"/>'s
/// <see cref="AppCatalogViewModel.SettingsPage"/>, with the scheduling panel still backed by
/// <see cref="ScheduleSettingsViewModel"/> because that owns the scheduled-task plumbing.</summary>
public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }
}
