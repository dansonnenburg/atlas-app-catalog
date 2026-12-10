namespace Winstall.Models;

/// <summary>Uniform result shape for every Direct/WSL/Semaphore action, so the Activity
/// Log and callers don't need per-service result types (Workflow-Console StepResult
/// pattern).</summary>
public sealed record ActionResult(bool Success, string Message, string? Details = null)
{
    public static ActionResult Ok(string message, string? details = null) => new(true, message, details);

    public static ActionResult Fail(string message, string? details = null) => new(false, message, details);

    /// <summary>The action was deliberately not attempted, because it cannot succeed as things stand -
    /// not an attempt that went wrong. Kept distinct from <see cref="Fail"/> so a batch can report
    /// "3 skipped" with a reason instead of "3 failed": a skip means nothing was run, nothing was
    /// changed, and there is something the user can do about it.</summary>
    public static ActionResult Skip(string message, string? details = null) =>
        new(false, message, details) { Skipped = true };

    /// <summary>True when this result came from <see cref="Skip"/>. <c>Success</c> stays false: a skip
    /// did not do the thing that was asked.</summary>
    public bool Skipped { get; init; }
}
