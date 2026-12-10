using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Winstall.Services;

namespace Atlas;

/// <summary>Where an uninstall entry was registered.</summary>
public enum InstallScope
{
    /// <summary>HKLM - installed for every user.</summary>
    Machine,

    /// <summary>HKCU - installed for this user only.</summary>
    User,
}

/// <summary>One row of "what is actually installed on this box", read from the Windows uninstall
/// registry hives. This is deliberately everything Windows knows about, not just Atlas's catalog:
/// the point of the view is to see and remove software the catalog has never heard of.</summary>
public sealed record InstalledApp(
    string DisplayName,
    string Version,
    string Publisher,
    string UninstallString,
    string QuietUninstallString = "",
    string InstallLocation = "",
    DateTime? InstallDate = null,
    long EstimatedSizeKb = 0,
    InstallScope Scope = InstallScope.Machine,
    string RegistryKey = "",
    string AboutUrl = "")
{
    /// <summary>Can this entry actually be removed? Plenty of registered entries have no uninstall
    /// command at all, and offering a dead button is worse than offering none.</summary>
    public bool CanUninstall => !string.IsNullOrWhiteSpace(UninstallString) || !string.IsNullOrWhiteSpace(QuietUninstallString);

    /// <summary>The catalog entry for this app, matched on display name, or null when it is not one
    /// of ours. Lets the view mark which rows Atlas manages.</summary>
    public CuratedApp? Curated =>
        CuratedAppCatalog.All.FirstOrDefault(c =>
            string.Equals(c.DisplayName, DisplayName, StringComparison.OrdinalIgnoreCase));

    public bool IsManagedByAtlas => Curated is not null;

    /// <summary>Human size, or empty when the installer never recorded one (very common).</summary>
    public string SizeLabel => EstimatedSizeKb switch
    {
        <= 0 => "",
        < 1024 => $"{EstimatedSizeKb} KB",
        < 1024 * 1024 => $"{EstimatedSizeKb / 1024.0:0.#} MB",
        _ => $"{EstimatedSizeKb / 1024.0 / 1024.0:0.##} GB",
    };
}

/// <summary>A runnable uninstall: the executable plus its already-split arguments.</summary>
/// <param name="IsMsi">True when this goes through msiexec, which is the case worth special-casing
/// because the registered string is an INSTALL command that has to be turned into a removal.</param>
public sealed record UninstallCommand(string FileName, IReadOnlyList<string> Arguments, bool IsMsi)
{
    /// <summary>For logs and confirmation prompts.</summary>
    public string Display => Arguments.Count == 0
        ? FileName
        : FileName + " " + string.Join(" ", Arguments);
}

/// <summary>Turns a registered uninstall string into something that can actually be launched.
///
/// Pure statics, so the fiddly cases are unit-testable without uninstalling anything: an MSI entry
/// records an <c>/I</c> (install) command that must be flipped to <c>/X</c> (remove), and an EXE
/// entry is a raw command line that needs quote-aware splitting.</summary>
public static class UninstallStringParser
{
    /// <summary>A product code, e.g. {90160000-008C-0000-1000-0000000FF1CE}.</summary>
    private static readonly Regex ProductCode = new(
        @"\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}",
        RegexOptions.Compiled);

    /// <summary>Does this uninstall string drive msiexec?</summary>
    public static bool IsMsiExec(string? uninstallString) =>
        !string.IsNullOrWhiteSpace(uninstallString) &&
        uninstallString.Contains("msiexec", StringComparison.OrdinalIgnoreCase);

    /// <summary>Build a launchable command from a registered uninstall string.
    ///
    /// <paramref name="quiet"/> adds the switches that suppress the installer's own UI. For MSI that
    /// is reliable (<c>/qn /norestart</c>); for an arbitrary EXE there is no universal silent switch,
    /// so a quiet request falls back to the vendor's QuietUninstallString if one was registered and
    /// otherwise just runs the normal command with its UI.</summary>
    public static UninstallCommand? Parse(string? uninstallString, bool quiet = false)
    {
        if (string.IsNullOrWhiteSpace(uninstallString)) return null;

        var raw = uninstallString.Trim();

        if (IsMsiExec(raw))
        {
            var code = ProductCode.Match(raw);
            if (!code.Success) return null; // an msiexec line with no product code is unusable

            var args = new List<string> { "/x", code.Value };
            if (quiet) { args.Add("/qn"); args.Add("/norestart"); }
            return new UninstallCommand("msiexec.exe", args, IsMsi: true);
        }

        var tokens = InstallerRunner.SplitArgs(raw);
        if (tokens.Count == 0) return null;

        return new UninstallCommand(tokens[0], tokens.Skip(1).ToList(), IsMsi: false);
    }

    /// <summary>Pick the best command for an entry: the vendor's own silent string when one exists
    /// and a quiet run was asked for, else the normal one.</summary>
    public static UninstallCommand? For(InstalledApp app, bool quiet = false)
    {
        if (quiet && !string.IsNullOrWhiteSpace(app.QuietUninstallString))
            return HardenInno(Parse(app.QuietUninstallString, quiet: false));

        return Parse(app.UninstallString, quiet);
    }

    /// <summary>An Inno Setup uninstaller, which registers itself as unins000.exe beside the app.</summary>
    private static bool IsInnoUninstaller(string fileName)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(fileName);
        return name.StartsWith("unins", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Top up an Inno uninstaller's switches so an unattended run really is unattended.
    ///
    /// Inno writes its own QuietUninstallString as <c>/SILENT</c>, which per the documentation skips
    /// the "are you sure" and "finished" boxes but still shows a progress window, and leaves any other
    /// message box in place. <c>/VERYSILENT</c> drops the window and <c>/SUPPRESSMSGBOXES</c> answers
    /// the rest; <c>/NORESTART</c> stops an uninstaller deciding to reboot the machine on its own.
    /// Neither switch can suppress a box raised by the installer's own [Code] MsgBox, and nothing
    /// bypasses UAC - an uninstaller needing elevation will still prompt.
    /// See https://jrsoftware.org/ishelp/topic_uninstcmdline.htm.
    ///
    /// Only ever adds switches, and only to an uninstaller recognisably Inno's, so a vendor string
    /// that already says what it wants is left alone.</summary>
    private static UninstallCommand? HardenInno(UninstallCommand? command)
    {
        if (command is null || command.IsMsi || !IsInnoUninstaller(command.FileName)) return command;

        var args = command.Arguments.ToList();
        bool Has(string flag) => args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

        // /VERYSILENT supersedes /SILENT, so replace rather than stack them.
        if (!Has("/VERYSILENT"))
        {
            args.RemoveAll(a => a.Equals("/SILENT", StringComparison.OrdinalIgnoreCase));
            args.Add("/VERYSILENT");
        }
        if (!Has("/SUPPRESSMSGBOXES")) args.Add("/SUPPRESSMSGBOXES");
        if (!Has("/NORESTART")) args.Add("/NORESTART");

        return command with { Arguments = args };
    }

    /// <summary>Parse the MSI <c>InstallDate</c> value (<c>yyyyMMdd</c>). Rejects a date in the
    /// future, which some installers write when the clock is wrong - PatchMyPC does the same, and a
    /// nonsense date is worse than none.</summary>
    public static DateTime? ParseInstallDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        if (!DateTime.TryParseExact(value.Trim(), "yyyyMMdd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return null;

        return parsed.Date > DateTime.Today ? null : parsed;
    }
}
