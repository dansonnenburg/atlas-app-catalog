using Winstall.Models;

namespace Winstall.Services;

/// <summary>Which of the two unattended passes owns an update.
///
/// There have to be two, because winget draws a hard line through the middle of the catalog: an app
/// installed for all users needs administrator rights to update, and an app installed just for this
/// user is REFUSED from an administrator process (<c>0x8A15007D</c>, ADMIN_CONTEXT_ACTION_PROHIBITED).
/// No single process can do both, so the elevated scheduled task takes <see cref="Machine"/> and a
/// normal-rights task takes <see cref="User"/>.</summary>
public enum UpdateScope
{
    User,
    Machine,
}

public static class UpdateScopeRouter
{
    /// <summary>The scope a process should handle when none is asked for: whatever its own token can
    /// actually do.</summary>
    public static UpdateScope ForToken(bool isElevated) => isElevated ? UpdateScope.Machine : UpdateScope.User;

    /// <summary>Parse <c>--scope user|machine</c> from a command line; null when absent or unknown, so
    /// the caller falls back to <see cref="ForToken"/>.</summary>
    public static UpdateScope? Parse(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count - 1; i++)
        {
            if (!string.Equals(args[i], "--scope", StringComparison.OrdinalIgnoreCase)) continue;
            return args[i + 1].ToLowerInvariant() switch
            {
                "user" => UpdateScope.User,
                "machine" => UpdateScope.Machine,
                _ => null,
            };
        }
        return null;
    }

    /// <summary>Which pass updates this app.
    ///
    /// Chocolatey is always machine: it refuses every operation without admin. A winget-family app is
    /// machine when it is registered for all users and not also for this user. Everything else -
    /// per-user and portable winget packages, Store apps, and anything whose registration we could not
    /// find - is user. Guessing "user" for an unknown is the safe direction: a wrong user guess fails
    /// with a clear "needs admin", while a wrong machine guess would hit 0x8A15007D every night.</summary>
    public static UpdateScope ScopeOf(string source, string? displayName, ISet<string> machineOnlyNames)
    {
        if (string.Equals(source, "chocolatey", StringComparison.OrdinalIgnoreCase)) return UpdateScope.Machine;

        var wingetFamily = string.Equals(source, "winget", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(source, "msstore", StringComparison.OrdinalIgnoreCase);
        if (!wingetFamily || string.IsNullOrWhiteSpace(displayName)) return UpdateScope.User;

        // A Store app is installed per user by construction.
        if (string.Equals(source, "msstore", StringComparison.OrdinalIgnoreCase)) return UpdateScope.User;

        return machineOnlyNames.Contains(displayName.Trim()) ? UpdateScope.Machine : UpdateScope.User;
    }

    /// <summary><see cref="ScopeOf(string, string?, ISet{string})"/> for an upgrade, by the name winget
    /// reported, which is the uninstall entry's DisplayName for an ARP-matched package.</summary>
    public static UpdateScope ScopeOf(PackageUpgrade upgrade, ISet<string> machineOnlyNames) =>
        ScopeOf(upgrade.Source, upgrade.Name, machineOnlyNames);
}
