using System.Runtime.Versioning;

namespace Winstall.Services;

/// <summary>Fallback install-directory hints for winget apps whose uninstall registry entry carries
/// no usable path (OBS is the motivating case: blank InstallLocation/UninstallString/DisplayIcon).
/// Keyed by winget id, these let <see cref="FileLockDetector"/> scan the right directory so blockers
/// are still found. Small and curated - the registry locator (<see cref="InstalledAppLocator"/>)
/// covers the vast majority; this is the long tail.</summary>
[SupportedOSPlatform("windows")]
public static class WellKnownInstallDirs
{
    public static IReadOnlyList<string> ForWingetId(string? wingetId)
    {
        if (string.IsNullOrWhiteSpace(wingetId) || !OperatingSystem.IsWindows())
            return Array.Empty<string>();

        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData); // C:\ProgramData
        var map = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            // OBS has TWO blocker locations: its install ROOT (virtual-cam DLL under data\obs-plugins)
            // AND C:\ProgramData\obs-studio-hook (graphics-hook*.dll, held open by any GPU-captured app
            // like a browser or ollama). Both must be scanned or the installer fails "files in use".
            ["OBSProject.OBSStudio"] = new[]
            {
                Path.Combine(pf, "obs-studio"),
                Path.Combine(common, "obs-studio-hook"),
            },
        };

        return map.TryGetValue(wingetId, out var candidates)
            ? candidates.Where(Directory.Exists).ToList()
            : Array.Empty<string>();
    }
}
