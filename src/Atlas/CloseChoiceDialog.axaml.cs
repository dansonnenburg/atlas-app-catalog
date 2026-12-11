using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Atlas;

/// <summary>The answer to "minimise or exit?": Tray or Exit, and whether to stop asking. Cancel is
/// a null result.</summary>
public sealed record CloseChoice(CloseButtonAction Action, bool Remember);

/// <summary>Asked when the close button is set to Ask. Minimise to tray is the default button
/// (Enter), Cancel is Escape and the title-bar X.</summary>
public partial class CloseChoiceDialog : Window
{
    public CloseChoiceDialog()
    {
        InitializeComponent();
    }

    /// <summary>Show it over the main window and wait for the answer.</summary>
    public static Task<CloseChoice?> AskAsync(Window owner) =>
        new CloseChoiceDialog().ShowDialog<CloseChoice?>(owner);

    /// <summary>The choice a button makes, read with the checkbox as it stands. Separate from the
    /// click handlers so a headless test can check it without a real click.</summary>
    internal CloseChoice Choose(CloseButtonAction action) =>
        new(action, RememberBox.IsChecked == true);

    private void OnTray(object? sender, RoutedEventArgs e) => Close(Choose(CloseButtonAction.Tray));

    private void OnExit(object? sender, RoutedEventArgs e) => Close(Choose(CloseButtonAction.Exit));

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
