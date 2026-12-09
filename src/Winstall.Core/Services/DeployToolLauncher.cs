using System.Diagnostics;
using Winstall.Models;

namespace Winstall.Services;

/// <summary>Locates and launches a product's deploy executable (e.g. Atlas.Deploy.exe), passing it a
/// <see cref="DeploymentSpec"/> as a temp JSON file, and returns the classified result. Product-neutral:
/// the caller supplies the exe name (and optional env-var override). When the deploy exe isn't found
/// (e.g. the app was copied without it), <see cref="RunAsync"/> returns null so the caller can fall
/// back to its direct install path - nothing regresses.</summary>
public sealed class DeployToolLauncher
{
    private readonly string _exeName;
    private readonly string? _envOverride;

    /// <param name="exeName">The deploy exe filename beside the app, e.g. "Atlas.Deploy.exe".</param>
    /// <param name="envOverrideVar">Optional env var that, if set to a file path, overrides discovery.</param>
    public DeployToolLauncher(string exeName, string? envOverrideVar = null)
    {
        _exeName = exeName;
        _envOverride = envOverrideVar;
    }

    /// <summary>The deploy exe: an explicit override, else beside this process, else null.</summary>
    public string? ResolveDeployExe()
    {
        var env = _envOverride is null ? null : Environment.GetEnvironmentVariable(_envOverride);
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;

        foreach (var dir in CandidateDirs())
        {
            var candidate = Path.Combine(dir, _exeName);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public bool IsAvailable => ResolveDeployExe() is not null;

    private static IEnumerable<string> CandidateDirs()
    {
        yield return AppContext.BaseDirectory;
        var procDir = Path.GetDirectoryName(Environment.ProcessPath ?? "");
        if (!string.IsNullOrEmpty(procDir)) yield return procDir;
    }

    /// <summary>Launch the deploy tool for this spec and wait for it; returns the classified result,
    /// or null when the deploy exe isn't available (caller should fall back).</summary>
    public async Task<DeploymentResult?> RunAsync(DeploymentSpec spec, Action<string>? log = null, CancellationToken ct = default)
    {
        var exe = ResolveDeployExe();
        if (exe is null)
        {
            log?.Invoke($"{_exeName} not found - using the direct install path.");
            return null;
        }

        var specPath = Path.Combine(Path.GetTempPath(), $"winstall-deploy-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(specPath, spec.ToJson(), ct);
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
            psi.ArgumentList.Add("--spec");
            psi.ArgumentList.Add(specPath);

            var proc = Process.Start(psi);
            if (proc is null) return null;

            await proc.WaitForExitAsync(ct);
            var result = DeploymentResult.From(proc.ExitCode);
            log?.Invoke($"{spec.DisplayTitle}: {result.Message}");
            return result;
        }
        finally
        {
            try { File.Delete(specPath); } catch { /* best-effort cleanup */ }
        }
    }
}
