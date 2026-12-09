using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Atlas.Deploy;

/// <summary>A minimal "a reboot is required - restart now?" dialog, built in code (no XAML) since
/// it's a one-off two-button prompt. Returns true if the user chose to restart now.</summary>
public static class RestartWindow
{
    public static Task<bool> AskAsync(Window owner, string appTitle)
    {
        var restartNow = new Button { Content = "Restart now", Padding = new Thickness(14, 8), HorizontalAlignment = HorizontalAlignment.Right };
        var later = new Button { Content = "Later", Padding = new Thickness(14, 8) };

        var win = new Window
        {
            Title = "Restart required",
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.Parse("#0C0E13")),
            Content = new StackPanel
            {
                Margin = new Thickness(22),
                Spacing = 14,
                Children =
                {
                    new TextBlock { Text = "Restart required", FontSize = 18, FontWeight = FontWeight.Bold, Foreground = Brushes.White },
                    new TextBlock
                    {
                        Text = $"{appTitle} was installed, but a restart is required to finish. Restart now?",
                        Foreground = new SolidColorBrush(Color.Parse("#C8CDD6")),
                        TextWrapping = TextWrapping.Wrap,
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 10,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Children = { later, restartNow },
                    },
                },
            },
        };

        restartNow.Click += (_, _) => win.Close(true);
        later.Click += (_, _) => win.Close(false);
        return win.ShowDialog<bool>(owner);
    }
}
