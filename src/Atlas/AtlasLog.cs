using System;
using System.IO;
using System.Text;
using System.Threading;

namespace Atlas;

public enum AtlasLogLevel { Debug, Info, Warn, Error, Off }

/// <summary>Atlas's one log file.
///
/// Before this there were three half-logs: an in-memory string the UI pane showed and then threw
/// away, one line per scheduled run, and the deploy tool's own file. Nothing joined them up, so "what
/// happened when that update failed last Tuesday" had no answer.
///
/// Levelled, timestamped, and rotated to a single <c>.old</c> generation at 5 MB, which is PMPC's
/// FileLogger sizing and about right for a desktop updater: big enough to hold weeks of ordinary
/// use, small enough to attach to a message. Writes are serialized by a lock and every failure is
/// swallowed - logging must never be the reason an install fails. A log on a full disk is a lost
/// log, not a lost update.</summary>
public static class AtlasLog
{
    private const long MaxBytes = 5 * 1024 * 1024;
    private static readonly object Gate = new();
    private static string? _path;
    private static AtlasLogLevel _level = AtlasLogLevel.Info;

    /// <summary>Where the log is written. Defaults beside the other Atlas state.</summary>
    public static string Path
    {
        get
        {
            lock (Gate)
            {
                return _path ??= System.IO.Path.Combine(AppCatalogSettingsStore.DefaultRoot(), "atlas.log");
            }
        }
    }

    public static string OldPath => System.IO.Path.ChangeExtension(Path, ".old.log");

    public static AtlasLogLevel Level
    {
        get { lock (Gate) return _level; }
        set { lock (Gate) _level = value; }
    }

    /// <summary>Point the log somewhere else - used by the settings page and by tests, which must
    /// never write to the real user's log.</summary>
    public static void Configure(string? path = null, AtlasLogLevel? level = null)
    {
        lock (Gate)
        {
            if (!string.IsNullOrWhiteSpace(path)) _path = path;
            if (level is not null) _level = level.Value;
        }
    }

    public static void Debug(string message) => Write(AtlasLogLevel.Debug, message);
    public static void Info(string message) => Write(AtlasLogLevel.Info, message);
    public static void Warn(string message) => Write(AtlasLogLevel.Warn, message);

    public static void Error(string message, Exception? ex = null) =>
        Write(AtlasLogLevel.Error, ex is null ? message : $"{message} - {ex.GetType().Name}: {ex.Message}");

    public static void Write(AtlasLogLevel level, string message)
    {
        if (level == AtlasLogLevel.Off) return;

        string path;
        lock (Gate)
        {
            if (_level == AtlasLogLevel.Off || level < _level) return;
            path = Path;
        }

        var line = Format(level, message, DateTimeOffset.Now);

        lock (Gate)
        {
            try
            {
                var dir = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                RotateIfNeeded(path);
                File.AppendAllText(path, line + Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception)
            {
                // Deliberate: a log that cannot be written must not break the operation it is
                // describing. There is nowhere to report this to that is any more reliable.
            }
        }
    }

    /// <summary>One log line. Pure + static so the format is unit-testable without a disk.</summary>
    internal static string Format(AtlasLogLevel level, string message, DateTimeOffset when) =>
        $"{when:yyyy-MM-dd HH:mm:ss.fff}  {level.ToString().ToUpperInvariant(),-5}  " +
        $"[{Environment.CurrentManagedThreadId:D2}]  {Collapse(message)}";

    /// <summary>A multi-line message (a winget transcript, a stack trace) folded onto one line, so
    /// one log line is always one event and the file stays greppable.</summary>
    internal static string Collapse(string message) =>
        string.IsNullOrEmpty(message)
            ? ""
            : message.Replace("\r\n", " | ").Replace('\n', '|').Replace('\r', '|').Trim();

    /// <summary>Keep exactly one previous generation. Two files of known maximum size beat an
    /// unbounded pile of numbered ones that nobody ever deletes.</summary>
    private static void RotateIfNeeded(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < MaxBytes) return;

            var old = System.IO.Path.ChangeExtension(path, ".old.log");
            if (File.Exists(old)) File.Delete(old);
            File.Move(path, old);
        }
        catch (IOException)
        {
            // Another process has it open; it will rotate on a later write.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>The folder holding the log, for an "open log folder" button.</summary>
    public static string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
}
