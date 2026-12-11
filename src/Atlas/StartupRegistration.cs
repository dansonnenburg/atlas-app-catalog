using System;
using System.IO;
using Microsoft.Win32;

namespace Atlas;

/// <summary>The per-user Run key, behind an interface so tests never touch the real registry.</summary>
public interface IRunKey
{
    string? Get(string name);
    void Set(string name, string command);
    void Delete(string name);
}

/// <summary>HKCU\Software\Microsoft\Windows\CurrentVersion\Run.</summary>
public sealed class CurrentUserRunKey : IRunKey
{
    private const string Path = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public string? Get(string name)
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var key = Registry.CurrentUser.OpenSubKey(Path);
        return key?.GetValue(name) as string;
    }

    public void Set(string name, string command)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var key = Registry.CurrentUser.CreateSubKey(Path);
        key.SetValue(name, command, RegistryValueKind.String);
    }

    public void Delete(string name)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var key = Registry.CurrentUser.OpenSubKey(Path, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }
}

/// <summary>Keeps "start Atlas at logon" in step with the setting.
///
/// A plain Run value, not a scheduled task: Atlas runs with normal rights, so starting it needs no
/// prompt and nothing elevated - which is also why this lives in HKCU and can be added or removed
/// without asking for administrator approval.
///
/// Only an INSTALLED Atlas registers itself. A dev build run from <c>bin\</c> must never leave a
/// logon entry pointing at a build folder that is about to be cleaned.</summary>
public sealed class StartupRegistration
{
    private readonly IRunKey _runKey;
    private readonly Func<string?> _exePath;
    private readonly Func<string, bool> _isInstalledLocation;

    public StartupRegistration(
        IRunKey? runKey = null, Func<string?>? exePath = null, Func<string, bool>? isInstalledLocation = null)
    {
        _runKey = runKey ?? new CurrentUserRunKey();
        _exePath = exePath ?? (() => Environment.ProcessPath);
        _isInstalledLocation = isInstalledLocation ?? IsUnderProgramFiles;
    }

    /// <summary>The Run value's command: the exe quoted, plus the hidden-in-tray flag. Pure.</summary>
    public static string CommandFor(string exePath) => $"\"{exePath}\" {AtlasConstants.StartupArg}";

    /// <summary>Add, refresh or remove the Run value to match <paramref name="enabled"/>. Removal
    /// happens wherever Atlas runs from, so turning the setting off always works. Never throws.</summary>
    public void Apply(bool enabled)
    {
        try
        {
            if (!enabled)
            {
                if (_runKey.Get(AtlasConstants.RunValueName) is not null)
                    _runKey.Delete(AtlasConstants.RunValueName);
                return;
            }

            var exe = _exePath();
            if (string.IsNullOrWhiteSpace(exe) || !_isInstalledLocation(exe)) return;

            var command = CommandFor(exe);
            if (!string.Equals(_runKey.Get(AtlasConstants.RunValueName), command, StringComparison.OrdinalIgnoreCase))
                _runKey.Set(AtlasConstants.RunValueName, command);
        }
        catch (Exception ex)
        {
            AtlasLog.Warn($"Could not update the start-with-Windows entry: {ex.Message}");
        }
    }

    /// <summary>True when <paramref name="exePath"/> is under Program Files, where the MSI installs.</summary>
    public static bool IsUnderProgramFiles(string exePath)
    {
        foreach (var folder in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                 })
        {
            if (IsUnder(exePath, folder)) return true;
        }
        return false;
    }

    /// <summary>Whether <paramref name="path"/> sits inside <paramref name="folder"/>. Pure.</summary>
    public static bool IsUnder(string path, string folder)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(folder)) return false;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Carries the 1.8.0 start-with-Windows default onto settings written before it existed, once
/// - the same pattern, and the same reasons, as <see cref="TrayDefaults"/>.</summary>
public static class StartupDefaults
{
    public static bool Apply(AppCatalogSettings settings)
    {
        if (settings.StartupDefaultsApplied) return false;
        settings.StartWithWindows = true;
        settings.StartupDefaultsApplied = true;
        AtlasLog.Info("Settings migration: Atlas now starts with Windows, hidden in the notification area.");
        return true;
    }
}
