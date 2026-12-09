#if WINDOWS
using System.Runtime.Versioning;
using Microsoft.Toolkit.Uwp.Notifications;

namespace Atlas;

/// <summary>Native Windows toast for the scheduled update check ("N apps have updates available").
/// Uses Microsoft.Toolkit.Uwp.Notifications, whose <c>ToastNotificationManagerCompat</c> auto-registers
/// the AUMID + COM activator for this unpackaged single-file exe - no manual shortcut/AUMID plumbing.
/// Best-effort by design: any failure is swallowed so a toast problem never fails the update check.
/// Clicking the toast launches the exe (via the COM activator); without the <c>--check-updates</c>
/// flag it opens the normal GUI, which auto-detects updates on load.
///
/// Windows-only: on the net8.0 (macOS/Linux) build this whole type compiles to the no-op below.</summary>
[SupportedOSPlatform("windows")]
public static class ToastNotifier
{
    public static void ShowUpdatesAvailable(int count)
    {
        if (count <= 0) return;
        try
        {
            new ToastContentBuilder()
                .AddArgument("action", "openUpdates")
                .AddText("Updates available")
                .AddText(count == 1
                    ? "1 app has an update ready in App Catalog."
                    : $"{count} apps have updates ready in App Catalog.")
                .Show();
        }
        catch
        {
            // Toast is a convenience; never let a notification failure break the headless check.
        }
    }
}
#else
namespace Atlas;

/// <summary>No-op toast stub for non-Windows builds (no WinRT notification API available).</summary>
public static class ToastNotifier
{
    public static void ShowUpdatesAvailable(int count) { /* no desktop-toast equivalent wired yet */ }
}
#endif
