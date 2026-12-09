namespace Winstall.Models;

/// <summary>Uniform result shape for every Direct/WSL/Semaphore action, so the Activity
/// Log and callers don't need per-service result types (Workflow-Console StepResult
/// pattern).</summary>
public sealed record ActionResult(bool Success, string Message, string? Details = null)
{
    public static ActionResult Ok(string message, string? details = null) => new(true, message, details);

    public static ActionResult Fail(string message, string? details = null) => new(false, message, details);
}
