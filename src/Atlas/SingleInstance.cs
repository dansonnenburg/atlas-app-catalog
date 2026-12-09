using System;
using System.Threading;

namespace Atlas;

/// <summary>Keeps one Atlas UI at a time, and lets a headless run know one is open.
///
/// Both matter now that installs go on a queue: a scheduled `--update-all` firing while an
/// interactive batch is mid-flight would have two processes driving the same package managers at
/// once, which is how you get a half-installed app and two logs that each tell half the story.
///
/// A named <see cref="Semaphore"/> rather than a <see cref="Mutex"/>, deliberately. A mutex is owned
/// by a thread and is re-entrant for its owner, so <see cref="IsUiOpen"/> would report "free" when
/// called on the thread already holding it - fine across processes, quietly wrong in-process, and
/// not a distinction worth relying on. A semaphore counts, so the second claim fails whoever makes
/// it. Either way it is a kernel object, not a lock file, so a crash cannot leave the flag stuck:
/// the OS reclaims it when the last handle closes.</summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Semaphore? _slot;

    private SingleInstance(Semaphore? slot, bool acquired)
    {
        _slot = slot;
        Acquired = acquired;
    }

    /// <summary>True when this process now owns the UI slot. False means another Atlas window is
    /// already open and this one should bow out.</summary>
    public bool Acquired { get; }

    /// <summary>Claim the UI slot. Never throws: if the semaphore cannot be created at all (an
    /// unusual permissions setup), we report success rather than refusing to start - a second
    /// window is a far smaller problem than an app that will not open.
    ///
    /// <paramref name="slotName"/> exists for tests. The real slot is a single machine-wide name, so
    /// a test that used it would pass or fail depending on whether Atlas happened to be open on the
    /// machine running the suite - which is exactly how it failed first.</summary>
    public static SingleInstance Claim(string? slotName = null)
    {
        try
        {
            var slot = Open(slotName);
            if (slot.WaitOne(TimeSpan.Zero)) return new SingleInstance(slot, true);

            slot.Dispose();
            return new SingleInstance(null, false);
        }
        catch (Exception)
        {
            return new SingleInstance(null, true);
        }
    }

    /// <summary>Whether an Atlas UI is open right now, without claiming the slot. Used by the
    /// headless paths to stand down instead of fighting an interactive session.</summary>
    public static bool IsUiOpen(string? slotName = null)
    {
        try
        {
            using var slot = Open(slotName);
            if (!slot.WaitOne(TimeSpan.Zero)) return true;

            // It was free; put it straight back so this probe changes nothing.
            slot.Release();
            return false;
        }
        catch (Exception)
        {
            // Can't tell. Assume nobody is there, so a scheduled run is never silently skipped
            // forever by a probe that cannot work on this machine.
            return false;
        }
    }

    private static Semaphore Open(string? slotName) =>
        new(initialCount: 1, maximumCount: 1, slotName ?? AtlasConstants.UiSlotName);

    public void Dispose()
    {
        if (_slot is null) return;
        try { if (Acquired) _slot.Release(); } catch (SemaphoreFullException) { /* already released */ }
        _slot.Dispose();
    }
}
