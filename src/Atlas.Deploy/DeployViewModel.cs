using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Winstall.Models;
using Winstall.Services;

namespace Atlas.Deploy;

/// <summary>Drives one deployment and is the <see cref="IDeploymentUi"/> the Core runner talks to:
/// progress text + a live log on the ProgressWindow, and the modal close-apps Welcome dialog. On a
/// reboot-required result it offers to restart.</summary>
public partial class DeployViewModel : ObservableObject, IDeploymentUi
{
    private readonly DeploymentSpec _spec;
    private Window? _owner;

    public DeployViewModel(DeploymentSpec spec)
    {
        _spec = spec;
        Title = spec.DisplayTitle;
    }

    public string Title { get; }

    [ObservableProperty] private string status = "Preparing...";
    [ObservableProperty] private string logText = "";

    public async Task<DeploymentResult> RunAsync(Window owner)
    {
        _owner = owner;
        DeployFileLog.Write($"=== Deploy {_spec.DisplayTitle} ({_spec.Operation} {_spec.Kind} {_spec.WingetId ?? _spec.InstallerPath}, {_spec.Mode}) ===");

        DeploymentResult result;
        try { result = await new LocalDeploymentRunner().RunAsync(_spec, this); }
        catch (Exception ex) { result = new DeploymentResult(DeploymentOutcome.Failed, 1, ex.Message); }

        Status = result.Message;
        DeployFileLog.Write($"=== Result: {result.Outcome} (exit {result.ExitCode}) - {result.Message} ===");

        if (result.Outcome == DeploymentOutcome.RebootRequired)
        {
            if (await RestartWindow.AskAsync(owner, Title)) TryRestart();
        }
        else
        {
            await Task.Delay(1400); // let the user read the final status
        }

        return result;
    }

    // --- IDeploymentUi ---

    public void Log(string line)
    {
        DeployFileLog.Write(line);
        Dispatcher.UIThread.Post(() => LogText += line + Environment.NewLine);
    }

    public void Progress(string step)
    {
        DeployFileLog.Write("[step] " + step);
        Dispatcher.UIThread.Post(() => Status = step);
    }

    public async Task<CloseDecision> PromptCloseAsync(IReadOnlyList<string> appNames, int defersRemaining, bool allowDefer)
    {
        if (_owner is null) return CloseDecision.Close;

        async Task<CloseDecision> ShowAsync()
        {
            var dialog = new WelcomeWindow
            {
                DataContext = new WelcomeViewModel(Title, appNames, defersRemaining, allowDefer),
            };
            return await dialog.ShowDialog<CloseDecision>(_owner!);
        }

        return Dispatcher.UIThread.CheckAccess()
            ? await ShowAsync()
            : await Dispatcher.UIThread.InvokeAsync(ShowAsync);
    }

    private static void TryRestart()
    {
        try
        {
            Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 5") { UseShellExecute = false, CreateNoWindow = true });
        }
        catch { /* best-effort */ }
    }
}
