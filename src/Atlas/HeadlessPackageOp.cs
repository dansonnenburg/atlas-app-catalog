using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Winstall.Models;
using Winstall.Services;

namespace Atlas;

/// <summary><c>Atlas.exe --run-op &lt;install|upgrade|uninstall&gt; &lt;source&gt; &lt;id&gt; [name]</c>: one
/// package operation, no window, exit code = success.
///
/// It exists so the window - which now always runs with normal rights - can still drive a manager
/// that refuses to work without them. Chocolatey is the case: every choco install/upgrade/uninstall
/// needs administrator rights. The window launches this elevated (one UAC prompt, which the user
/// sees and answers, so a package id arriving on the command line is consented to) and waits for
/// it. Output goes to atlas.log, which the window already shows.</summary>
public static class HeadlessPackageOp
{
    public const string Arg = "--run-op";

    /// <summary>The parsed request, or null when the arguments don't form one. Pure.</summary>
    public static (DeployOperation Op, string Source, string Id, string Name)? Parse(IReadOnlyList<string> args)
    {
        var i = IndexOf(args, Arg);
        if (i < 0 || args.Count < i + 4) return null;

        DeployOperation? op = args[i + 1].ToLowerInvariant() switch
        {
            "install" => DeployOperation.Install,
            "upgrade" => DeployOperation.Upgrade,
            "uninstall" => DeployOperation.Uninstall,
            _ => null,
        };
        var source = args[i + 2];
        var id = args[i + 3];
        if (op is null || string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(id)) return null;

        var name = args.Count > i + 4 && !args[i + 4].StartsWith("--", StringComparison.Ordinal) ? args[i + 4] : id;
        return (op.Value, source, id, name);
    }

    /// <summary>The argument list that asks for <paramref name="op"/>. The inverse of
    /// <see cref="Parse"/>, so the window and this entry point cannot drift apart.</summary>
    public static IReadOnlyList<string> BuildArgs(DeployOperation op, string source, string id, string name) =>
        new[] { Arg, op.ToString().ToLowerInvariant(), source, id, name };

    public static int Run(IReadOnlyList<string> args)
    {
        var request = Parse(args);
        if (request is null)
        {
            Console.Error.WriteLine("usage: Atlas.exe --run-op <install|upgrade|uninstall> <source> <id> [name]");
            return 2;
        }

        var (op, sourceId, id, name) = request.Value;
        try
        {
            var settings = PinMigration.LoadMigrated(new AppCatalogSettingsStore());
            AtlasLog.Configure(settings.LogPath, settings.LogLevel);

            var source = new PackageSourceRegistry().ById(sourceId);
            if (source is null)
            {
                AtlasLog.Warn($"[run-op] {sourceId} isn't available on this device.");
                return 3;
            }

            void Log(string line) => AtlasLog.Info("[run-op] " + line);
            var package = new PackageSearchResult(id, name, "", sourceId);
            var wait = new InstallerWait();
            var result = wait.RunAsync(() => op switch
                {
                    DeployOperation.Install => source.InstallAsync(package, Log),
                    DeployOperation.Upgrade => source.UpgradeAsync(package, Log),
                    _ => source.UninstallAsync(package, Log),
                },
                r => !r.Success && WingetExitCodes.IsInstallerBusyMessage(r.Message), Log)
                .GetAwaiter().GetResult();

            Log($"{name}: {(result.Success ? "done" : "FAILED")} - {result.Message}");
            return result.Success ? 0 : 1;
        }
        catch (Exception ex)
        {
            AtlasLog.Error("[run-op] failed", ex);
            return 99;
        }
    }

    private static int IndexOf(IReadOnlyList<string> args, string flag)
    {
        for (var i = 0; i < args.Count; i++)
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }
}
