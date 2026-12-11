using System;
using System.Threading;

namespace Atlas;

/// <summary>Tells an unattended run that the window's install queue is working right now.
///
/// It replaces "is the window open?" as the reason a scheduled update stands down. Atlas now lives in
/// the tray from logon, so the window is effectively always open - had the old test stayed, no
/// scheduled update would ever have run again. What actually collides is two processes driving the
/// package managers at once, and that is only true while the queue has work.
///
/// A named manual-reset event in the <c>Global\</c> namespace, because the elevated and S4U scheduled
/// tasks run in session 0 and cannot see the window's session-local objects. Creating a named event
/// needs no special privilege (only file-mapping objects need SeCreateGlobalPrivilege). If Global
/// is refused, it falls back to Local and an unattended run simply can't see it - the same behaviour
/// as before this existed, never worse. The event lives only as long as the window holds it, so a
/// crash can never leave it stuck "busy".</summary>
public sealed class UiBusySignal : IDisposable
{
    /// <summary>The machine-wide name. A test run (which redirects Atlas's data with
    /// <see cref="AtlasConstants.AppDataOverrideVar"/>) gets a name of its own, so running the suite
    /// on a machine where Atlas is open can never make a real scheduled update stand down.</summary>
    public static string DefaultName
    {
        get
        {
            const string name = @"Global\Atlas.AppCatalog.QueueBusy";
            var overrideDir = Environment.GetEnvironmentVariable(AtlasConstants.AppDataOverrideVar);
            return string.IsNullOrEmpty(overrideDir)
                ? name
                : name + "." + (uint)StringComparer.OrdinalIgnoreCase.GetHashCode(overrideDir);
        }
    }

    private readonly EventWaitHandle? _event;

    public UiBusySignal(string? name = null)
    {
        var n = name ?? DefaultName;
        try
        {
            _event = new EventWaitHandle(false, EventResetMode.ManualReset, n);
        }
        catch (Exception)
        {
            try
            {
                _event = new EventWaitHandle(false, EventResetMode.ManualReset,
                    n.Replace(@"Global\", @"Local\", StringComparison.Ordinal));
            }
            catch (Exception ex)
            {
                _event = null;
                AtlasLog.Warn($"Could not create the queue-busy signal: {ex.Message}");
            }
        }
    }

    /// <summary>Raise or lower the flag. Idempotent; safe to call on every queue change.</summary>
    public void Set(bool busy)
    {
        try
        {
            if (busy) _event?.Set();
            else _event?.Reset();
        }
        catch (ObjectDisposedException) { /* shutting down */ }
    }

    /// <summary>Whether a window's queue is busy right now, from any process or session. False when
    /// there is no window, or when the signal can't be opened at all.</summary>
    public static bool IsBusy(string? name = null)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(name ?? DefaultName, out var e)) return false;
            using (e) return e.WaitOne(TimeSpan.Zero);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Dispose() => _event?.Dispose();
}
