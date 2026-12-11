using System;
using System.Threading;

namespace Atlas;

/// <summary>Lets a second launch bring the running Atlas's window forward.
///
/// Atlas keeps one window, and now lives in the tray from logon, so a Start Menu click, a taskbar
/// click or a toast click almost always lands while it is already running. Before this, that second
/// copy simply exited - the user clicked and nothing appeared. Now it sets this event and exits, and
/// the running Atlas shows its window.
///
/// An auto-reset event waited on by the thread pool (no dedicated thread). Session-local, because a
/// second launch always comes from the same desktop session as the window it wants.</summary>
public sealed class ShowSignal : IDisposable
{
    private readonly EventWaitHandle? _event;
    private readonly RegisteredWaitHandle? _wait;

    /// <param name="onShow">Called on a thread-pool thread each time a second launch asks; marshal to
    /// the UI thread yourself.</param>
    public ShowSignal(Action onShow, string? name = null)
    {
        try
        {
            _event = new EventWaitHandle(false, EventResetMode.AutoReset, name ?? AtlasConstants.ShowSignalName);
            _wait = ThreadPool.RegisterWaitForSingleObject(
                _event, (_, _) => onShow(), null, Timeout.Infinite, executeOnlyOnce: false);
        }
        catch (Exception ex)
        {
            AtlasLog.Warn($"Could not listen for a second launch: {ex.Message}");
        }
    }

    /// <summary>Ask the running Atlas to show itself. False when none is listening.</summary>
    public static bool Request(string? name = null)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(name ?? AtlasConstants.ShowSignalName, out var e)) return false;
            using (e) return e.Set();
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _wait?.Unregister(null);
        _event?.Dispose();
    }
}
