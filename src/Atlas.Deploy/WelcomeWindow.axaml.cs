using System;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Winstall.Services;

namespace Atlas.Deploy;

public partial class WelcomeWindow : Window
{
    private DispatcherTimer? _timer;

    public WelcomeWindow()
    {
        AvaloniaXamlLoader.Load(this);
        DataContextChanged += OnDataContextChanged;
        Closed += (_, _) => _timer?.Stop(); // never leak the countdown timer (keeps the process alive)
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is not WelcomeViewModel vm) return;

        vm.Decided += decision =>
        {
            _timer?.Stop();
            Close(decision);
        };

        _timer?.Stop();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => vm.Tick();
        _timer.Start();
    }
}
