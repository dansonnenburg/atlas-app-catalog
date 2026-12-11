using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Winstall.Services;

namespace Atlas;

/// <summary>One create or delete in a batch. <see cref="XmlPath"/> null means delete.</summary>
public sealed record TaskBatchItem(string Name, string? XmlPath);

/// <summary>What happened to one item.</summary>
public sealed record TaskBatchResult(string Name, int Code, string Output);

/// <summary>Applies a whole schedule - every create and every delete - in ONE elevated process, so
/// saving the schedule costs one UAC prompt however many tasks change.
///
/// It needs elevation more often than it looks. A task with highest privileges needs admin to
/// register, and so - measured on Windows 11, "Access is denied" - does any task set to run whether
/// or not the user is signed in (S4U), even one with normal rights. And a task registered elevated is
/// then owned by Administrators, so removing it needs admin too. Done one schtasks call at a time,
/// that was up to five prompts for one Save.
///
/// The elevated half is <c>Atlas.exe --apply-tasks &lt;manifest&gt;</c>. It takes its orders from a
/// file the user's own processes could write, so it accepts only Atlas's own task names, and only
/// task definitions whose command is Atlas itself - it cannot be used to plant anything else.</summary>
public static class TaskBatch
{
    public const string Arg = "--apply-tasks";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Whether a plan has to go through the elevated batch at all. Pure.</summary>
    public static bool NeedsElevation(IEnumerable<PlannedTask> register, bool anyElevatedTaskToRemove) =>
        anyElevatedTaskToRemove || register.Any(t => ScheduledTaskService.NeedsElevationToRegister(t.Options));

    /// <summary>Why an item must be refused, or null when it is acceptable. Pure.</summary>
    public static string? Validate(TaskBatchItem item, string? xml, string atlasExe)
    {
        if (!ScheduleTaskPlan.AllTaskNames.Contains(item.Name, StringComparer.Ordinal))
            return $"'{item.Name}' is not an Atlas task.";
        if (item.XmlPath is null) return null;   // deleting one of our own names is always fine
        if (xml is null) return "the task definition could not be read.";

        var command = ExtractCommand(xml);
        return command is not null &&
               string.Equals(Path.GetFullPath(command), Path.GetFullPath(atlasExe), StringComparison.OrdinalIgnoreCase)
            ? null
            : $"'{item.Name}' does not run Atlas.";
    }

    /// <summary>The &lt;Command&gt; of a task definition, unescaped. Pure.</summary>
    public static string? ExtractCommand(string xml)
    {
        const string open = "<Command>", close = "</Command>";
        var i = xml.IndexOf(open, StringComparison.Ordinal);
        if (i < 0) return null;
        var j = xml.IndexOf(close, i, StringComparison.Ordinal);
        if (j < 0) return null;
        return System.Net.WebUtility.HtmlDecode(xml[(i + open.Length)..j]).Trim().Trim('"');
    }

    /// <summary>The window side: write the manifest, run the elevated half once, read the results.
    /// Returns null when the prompt was declined.</summary>
    /// <param name="requests">Name plus task XML to create, or name plus null to delete.</param>
    public static async Task<IReadOnlyList<TaskBatchResult>?> RunElevatedAsync(
        IReadOnlyList<(string Name, string? Xml)> requests, IElevatedRunner elevated, CancellationToken ct = default)
    {
        var dir = Path.Combine(Path.GetTempPath(), "atlas-tasks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var manifest = Path.Combine(dir, "manifest.json");
        try
        {
            var items = new List<TaskBatchItem>();
            for (var n = 0; n < requests.Count; n++)
            {
                var (name, xml) = requests[n];
                if (xml is null) { items.Add(new TaskBatchItem(name, null)); continue; }
                var path = Path.Combine(dir, $"task{n}.xml");
                // schtasks is documented to want UTF-16 for /XML.
                await File.WriteAllTextAsync(path, xml, System.Text.Encoding.Unicode, ct);
                items.Add(new TaskBatchItem(name, path));
            }
            await File.WriteAllTextAsync(manifest, JsonSerializer.Serialize(items, Json), ct);
            var code = await elevated.RunAsync(new[] { Arg, manifest }, ct);
            if (code is null) return null;

            var results = ResultsPath(manifest);
            return File.Exists(results)
                ? JsonSerializer.Deserialize<List<TaskBatchResult>>(await File.ReadAllTextAsync(results, ct)) ?? new()
                : items.Select(i => new TaskBatchResult(i.Name, code.Value, "no results were written")).ToList();
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* temp clean-up is best-effort */ }
        }
    }

    public static string ResultsPath(string manifest) => manifest + ".results.json";

    /// <summary>The elevated side: <c>Atlas.exe --apply-tasks &lt;manifest&gt;</c>.</summary>
    public static int Run(IReadOnlyList<string> args)
    {
        var i = args.ToList().FindIndex(a => string.Equals(a, Arg, StringComparison.OrdinalIgnoreCase));
        if (i < 0 || i + 1 >= args.Count || !File.Exists(args[i + 1])) return 2;

        var manifest = args[i + 1];
        var exe = Environment.ProcessPath ?? "";
        var svc = new ScheduledTaskService();
        var results = new List<TaskBatchResult>();

        try
        {
            var items = JsonSerializer.Deserialize<List<TaskBatchItem>>(File.ReadAllText(manifest)) ?? new();
            foreach (var item in items)
            {
                var xml = item.XmlPath is not null && File.Exists(item.XmlPath)
                    ? File.ReadAllText(item.XmlPath)
                    : null;
                if (Validate(item, xml, exe) is { } refused)
                {
                    results.Add(new TaskBatchResult(item.Name, -2, "refused: " + refused));
                    continue;
                }

                var (code, output) = item.XmlPath is null
                    ? svc.DeleteDirectAsync(item.Name).GetAwaiter().GetResult()
                    : svc.CreateFromXmlFileAsync(item.Name, item.XmlPath).GetAwaiter().GetResult();
                results.Add(new TaskBatchResult(item.Name, code, output));
            }
        }
        catch (Exception ex)
        {
            results.Add(new TaskBatchResult("(batch)", -1, ex.Message));
        }

        File.WriteAllText(ResultsPath(manifest), JsonSerializer.Serialize(results, Json));
        return results.All(r => r.Code == 0 || IsMissingTaskDelete(r)) ? 0 : 1;
    }

    /// <summary>A delete of a task that isn't there is not a failure.</summary>
    private static bool IsMissingTaskDelete(TaskBatchResult r) =>
        r.Output.Contains("cannot find", StringComparison.OrdinalIgnoreCase);
}
