using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Winstall.Services;

namespace Atlas.Deploy;

/// <summary>The close-apps Welcome dialog's VM (PSADT's Show-ADTInstallationWelcome): lists the apps
/// to close, a deferral option, and a countdown that auto-closes them when it hits zero. Raises
/// <see cref="Decided"/> with the user's choice; the window turns that into its dialog result.</summary>
public partial class WelcomeViewModel : ObservableObject
{
    public WelcomeViewModel(string title, IReadOnlyList<string> apps, int defersRemaining, bool allowDefer)
    {
        Title = title;
        AppList = string.Join(", ", apps.DefaultIfEmpty("(the app)"));
        DefersRemaining = defersRemaining;
        AllowDefer = allowDefer && defersRemaining > 0;
    }

    public string Title { get; }
    public string AppList { get; }
    public bool AllowDefer { get; }
    public int DefersRemaining { get; }

    public string Heading => $"Install {Title}";
    public string Message => $"{Title} can't be installed while these app(s) are open. Save your work - they must be closed to continue:";
    public string DeferLabel => $"Defer ({DefersRemaining} left)";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountdownLabel))]
    private int countdown = 60;

    public string CountdownLabel => $"These will be closed automatically in {Countdown}s.";

    /// <summary>Raised when the user (or the countdown) decides.</summary>
    public event Action<CloseDecision>? Decided;

    public void Tick()
    {
        if (Countdown <= 1) { Decided?.Invoke(CloseDecision.Close); return; }
        Countdown--;
    }

    [RelayCommand] private void CloseApps() => Decided?.Invoke(CloseDecision.Close);
    [RelayCommand] private void Defer() => Decided?.Invoke(CloseDecision.Defer);
    [RelayCommand] private void Cancel() => Decided?.Invoke(CloseDecision.Cancel);
}
