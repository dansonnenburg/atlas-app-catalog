using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Atlas.Deploy;

public partial class ProgressWindow : Window
{
    public ProgressWindow() => AvaloniaXamlLoader.Load(this);
}
