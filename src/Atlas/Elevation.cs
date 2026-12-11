using System;
using System.Security.Principal;

namespace Atlas;

/// <summary>Whether this process has administrator rights.
///
/// Since 1.8.0 Atlas deliberately runs WITHOUT them, and asks for approval only for the work that
/// needs it (<see cref="ElevatedRunner"/>, the elevated automatic-update task, Atlas.Deploy for a
/// machine-wide install). The reason is winget's hard line through the catalog: apps installed for
/// all users need administrator rights, and apps installed just for this user are refused from an
/// administrator process (<c>0x8A15007D</c>). The old "Restart as administrator" answer traded the
/// first problem for the second - it is how installing Claude Code failed - so it is gone.
///
/// Chocolatey still needs admin for everything: unelevated it prints a warning and a 20-second
/// "Do you want to continue?" that nothing answers (-y does not), then gives up. Atlas routes every
/// choco operation through <see cref="ElevatedRunner"/> instead.</summary>
public static class Elevation
{
    /// <summary>True when this process can do machine-wide installs. False off Windows, and false
    /// rather than throwing if the check itself fails.</summary>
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
}
