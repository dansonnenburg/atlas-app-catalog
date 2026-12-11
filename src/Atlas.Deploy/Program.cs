using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using Avalonia;
using Winstall.Models;
using Winstall.Services;

namespace Atlas.Deploy;

internal static class Program
{
    /// <summary>The deployment being run - loaded in Main before Avalonia starts.</summary>
    public static DeploymentSpec Spec { get; private set; } = new();

    /// <summary>Set by the UI flow; returned as the process exit code.</summary>
    public static int ExitCode { get; set; }

    [STAThread]
    public static int Main(string[] args)
    {
        var spec = LoadSpec(args);
        if (spec is null)
        {
            Console.Error.WriteLine("Atlas Deploy - usage:");
            Console.Error.WriteLine("  --spec <file.json>         run a deployment spec");
            Console.Error.WriteLine("  --winget <id> [--silent]   install a winget package id");
            Console.Error.WriteLine("  --msi <path>  [--silent]   install an MSI");
            Console.Error.WriteLine("  --exe <path>  [--silent]   run an EXE installer");
            return 2;
        }
        Spec = spec;

        // Machine-wide installers (OBS etc.) need admin. In interactive mode, relaunch elevated once
        // (a single UAC) so the whole flow - close blockers, install, block-execution - has the rights
        // it needs; otherwise winget's own mid-install elevation gets cancelled (0x800704C7).
        // Not for a per-user package (spec.Elevate false): winget refuses those from an administrator
        // process (0x8A15007D), so elevating here is what would break them.
        if (OperatingSystem.IsWindows() && spec.Mode == DeployUiMode.Interactive && spec.Elevate && !IsElevated())
            return RelaunchElevated(args);

        // Silent / NonInteractive: run headless (no window), auto-closing blockers.
        if (spec.Mode != DeployUiMode.Interactive)
        {
            DeployFileLog.Write($"=== Deploy {spec.DisplayTitle} ({spec.Operation} {spec.Kind} {spec.WingetId ?? spec.InstallerPath}, {spec.Mode}) ===");
            var ui = new SilentDeploymentUi(line => { Console.WriteLine(line); DeployFileLog.Write(line); });
            var result = new LocalDeploymentRunner().RunAsync(spec, ui).GetAwaiter().GetResult();
            DeployFileLog.Write($"=== Result: {result.Outcome} (exit {result.ExitCode}) - {result.Message} ===");
            return result.ExitCode;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return ExitCode;
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace();

    private static bool IsElevated()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    /// <summary>Relaunch this exe elevated with the same args (one UAC prompt); return its exit code.
    /// A declined prompt surfaces as ERROR_CANCELLED so the caller reports a clean cancellation.</summary>
    private static int RelaunchElevated(string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = Environment.ProcessPath ?? "Atlas.Deploy.exe",
                UseShellExecute = true,
                Verb = "runas",
                Arguments = string.Join(" ", args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)),
            };
            var proc = Process.Start(psi);
            if (proc is null) return 1;
            proc.WaitForExit();
            return proc.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            DeployFileLog.Write("Elevation was declined - cannot install without administrator rights.");
            return unchecked((int)0x800704C7); // ERROR_CANCELLED
        }
    }

    private static DeploymentSpec? LoadSpec(string[] args)
    {
        string? Val(string flag)
        {
            var i = Array.FindIndex(args, a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
        bool Has(string flag) => args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));

        DeploymentSpec? spec = null;
        if (Val("--spec") is { } specFile && File.Exists(specFile))
        {
            try { spec = DeploymentSpec.FromJson(File.ReadAllText(specFile)); }
            catch { return null; }
        }
        else if (Val("--winget") is { } id)
            spec = new DeploymentSpec { Kind = InstallKind.Winget, WingetId = id, Operation = DeployOperation.Install, DisplayName = id };
        else if (Val("--msi") is { } msi)
            spec = new DeploymentSpec { Kind = InstallKind.Msi, InstallerPath = msi, DisplayName = Path.GetFileName(msi) };
        else if (Val("--exe") is { } exe)
            spec = new DeploymentSpec { Kind = InstallKind.Exe, InstallerPath = exe, DisplayName = Path.GetFileName(exe) };

        if (spec is null) return null;
        if (Has("--silent")) spec.Mode = DeployUiMode.Silent;
        return spec;
    }
}
