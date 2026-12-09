using System;
using System.IO;

namespace Atlas.Deploy;

/// <summary>Appends every deploy run to %APPDATA%\Atlas\Deploy\deploy.log so a failed install can be
/// diagnosed afterward - the interactive window's log is otherwise lost when the tool exits. Best-effort
/// and thread-safe; a logging failure never affects the deployment.</summary>
public static class DeployFileLog
{
    private static readonly object Gate = new();
    private static readonly string LogPath = BuildPath();

    public static string DirectoryPath => Path.GetDirectoryName(LogPath)!;

    private static string BuildPath()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Atlas", "Deploy");
        try { Directory.CreateDirectory(dir); } catch { /* best-effort */ }
        return Path.Combine(dir, "deploy.log");
    }

    public static void Write(string line)
    {
        try
        {
            lock (Gate)
                File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}{Environment.NewLine}");
        }
        catch { /* never let logging break a deployment */ }
    }
}
