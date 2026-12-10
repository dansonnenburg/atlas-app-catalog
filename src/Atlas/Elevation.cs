using System;
using System.Diagnostics;
using System.Security.Principal;

namespace Atlas;

/// <summary>Whether this process has administrator rights, and how to get them.
///
/// It matters because Chocolatey's default install lives under C:\ProgramData and every
/// install / upgrade / uninstall it performs needs admin. Run unelevated, choco does not fail
/// fast: it prints a warning, asks "Do you want to continue?" with a 20-second timer, and since
/// nothing is there to answer, times out and gives up with "Chocolatey actions require an
/// elevated process". Passing -y does NOT answer that one - it is emitted before the usual
/// confirmation handling - so an unelevated Atlas can never drive choco, and the user sees a wall
/// of warning text rather than the one fact that matters.
///
/// winget is unaffected for most packages, which is why this stayed hidden.</summary>
public static class Elevation
{
    /// <summary>True when this process can do machine-wide installs. False off Windows, and false
    /// rather than throwing if the check itself fails - a wrong "yes" would send the user into an
    /// operation that cannot work.</summary>
    public static bool IsElevated
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                using var id = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>Start a second copy of Atlas with a UAC prompt. Returns false when the prompt is
    /// declined or elevation is impossible, so the caller can say so and carry on unelevated rather
    /// than closing a window the user still wants.
    ///
    /// The caller is responsible for shutting this instance down ONLY after a true result: Atlas
    /// holds a single-instance slot, and exiting first would leave the user with nothing if they
    /// then dismissed the prompt.</summary>
    public static bool TryRelaunchElevated()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe)) return false;

            var started = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true,   // required for the runas verb
                Verb = "runas",
            });
            return started is not null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // ERROR_CANCELLED - the user dismissed the UAC prompt. Not an error worth shouting about.
            return false;
        }
        catch (Exception ex)
        {
            AtlasLog.Warn($"Could not restart with administrator rights: {ex.Message}");
            return false;
        }
    }
}
