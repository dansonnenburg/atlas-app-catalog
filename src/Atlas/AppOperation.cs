using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Winstall.Models;

namespace Atlas;

/// <summary>Where a queued app operation has got to. Mirrors the two-stage pipeline in
/// <see cref="InstallQueue"/>: an op waits (<see cref="Queued"/>), is validated
/// (<see cref="Preparing"/>), then runs the package manager (<see cref="Running"/>), and ends in
/// exactly one terminal state.</summary>
public enum AppOperationStatus
{
    Queued,
    Preparing,
    Running,
    Done,
    Failed,

    /// <summary>Deliberately not attempted, because it could not have succeeded - see
    /// <see cref="Winstall.Models.ActionResult.Skip"/>. Distinct from Failed so a batch that hits a
    /// precondition reports it as something to fix rather than as breakage.</summary>
    Skipped,
    Cancelled,
}

/// <summary>One unit of work in the install queue: install, update or uninstall a single app.
/// Carries its own <see cref="CancellationTokenSource"/> so a user can cancel this app without
/// touching the rest of the batch, and exposes <see cref="Completion"/> so a caller can await just
/// this op. Observable because tiles bind straight to <see cref="Status"/> and
/// <see cref="Message"/>.</summary>
public sealed partial class AppOperation : ObservableObject
{
    private readonly TaskCompletionSource _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public AppOperation(AppTileViewModel tile, DeployOperation operation)
    {
        Tile = tile;
        Operation = operation;
    }

    public AppTileViewModel Tile { get; }

    public DeployOperation Operation { get; }

    /// <summary>Run without the interactive deploy window. Set for batch ops ("Update all",
    /// "Install selected"): an interactive deploy relaunches itself elevated and shows a window per
    /// app, so a ten-app batch would mean ten UAC prompts. A quiet run stays headless and closes
    /// blocking apps automatically instead of asking.</summary>
    public bool Quiet { get; init; }

    /// <summary>Cancels only this op. The queue also links the queue-wide token, so cancelling
    /// everything still works.</summary>
    public CancellationTokenSource Cancellation { get; } = new();

    /// <summary>Completes once the op reaches a terminal state - always successfully, even when the
    /// op itself failed or was cancelled; inspect <see cref="Status"/> for the outcome. Awaiting a
    /// batch should never throw because one app's installer misbehaved.</summary>
    public Task Completion => _completion.Task;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusLabel))]
    [NotifyPropertyChangedFor(nameof(IsFinished))]
    [NotifyPropertyChangedFor(nameof(IsActive))]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    private AppOperationStatus status = AppOperationStatus.Queued;

    /// <summary>The last thing that happened - the package manager's result message, or why it failed.</summary>
    [ObservableProperty] private string message = "";

    public bool IsFinished => Status is AppOperationStatus.Done or AppOperationStatus.Failed or AppOperationStatus.Cancelled;

    public bool IsActive => !IsFinished;

    /// <summary>Cancelling is pointless once the op has finished.</summary>
    public bool CanCancel => IsActive;

    /// <summary>The verb, for logs and the status line.</summary>
    public string Verb => Operation switch
    {
        DeployOperation.Install => "Install",
        DeployOperation.Upgrade => "Update",
        DeployOperation.Uninstall => "Uninstall",
        _ => Operation.ToString(),
    };

    /// <summary>What the tile shows while the op is in flight.</summary>
    public string StatusLabel => Status switch
    {
        AppOperationStatus.Queued => "Queued…",
        AppOperationStatus.Preparing => "Preparing…",
        AppOperationStatus.Running => Operation switch
        {
            DeployOperation.Install => "Installing…",
            DeployOperation.Upgrade => "Updating…",
            DeployOperation.Uninstall => "Uninstalling…",
            _ => "Working…",
        },
        AppOperationStatus.Done => "Done",
        AppOperationStatus.Failed => "Failed",
        AppOperationStatus.Cancelled => "Cancelled",
        _ => "",
    };

    public void Cancel()
    {
        try { Cancellation.Cancel(); } catch (ObjectDisposedException) { /* already finished */ }
    }

    /// <summary>Called by the queue once, when the op reaches a terminal state.</summary>
    internal void MarkFinished() => _completion.TrySetResult();
}
