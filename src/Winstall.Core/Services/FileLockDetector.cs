using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Winstall.Services;

/// <summary>A process holding one of the target's files open - the thing that makes an installer
/// fail with "files in use" (the OBS exit-code-6 case: Brave held obs-virtualcam-module64.dll,
/// ollama held graphics-hook64.dll).</summary>
public sealed record LockingProcess(int Pid, string ProcessName);

/// <summary>Finds the processes locking a set of files/directories via the Windows <b>Restart
/// Manager</b> API (the same mechanism Windows Update and PSADT use) - far more reliable than
/// guessing a close-list. Given an installed app's directory it enumerates the binaries and asks
/// the OS "who has these open?". Windows-only; returns empty everywhere else and never throws.</summary>
[SupportedOSPlatform("windows")]
public static class FileLockDetector
{
    /// <summary>Resolve the distinct processes locking any file under <paramref name="paths"/>
    /// (files are used directly; directories are scanned recursively for .dll/.exe, capped). Excludes
    /// critical processes and (unless <paramref name="includeSelf"/>) the current process - callers
    /// don't want to be told to close themselves; tests set it true to verify the plumbing.</summary>
    public static IReadOnlyList<LockingProcess> GetLockingProcesses(
        IReadOnlyList<string> paths, int maxFiles = 1000, bool includeSelf = false)
    {
        if (!OperatingSystem.IsWindows() || paths is null || paths.Count == 0)
            return Array.Empty<LockingProcess>();

        var files = ExpandToFiles(paths, maxFiles);
        if (files.Count == 0) return Array.Empty<LockingProcess>();

        // RmStartSession WRITES the session key back into this buffer (it must hold CCH_RM_SESSION_KEY
        // + null); a full 36-char GUID leaves ample room (the exact-fit 32-char "N" form is riskier).
        var key = Guid.NewGuid().ToString();
        if (RmStartSession(out var session, 0, key) != 0) return Array.Empty<LockingProcess>();

        try
        {
            if (RmRegisterResources(session, (uint)files.Count, files.ToArray(), 0, null, 0, null) != 0)
                return Array.Empty<LockingProcess>();

            uint needed = 0, have = 0, reason = 0;
            var rc = RmGetList(session, out needed, ref have, null, ref reason);
            if (needed == 0) return Array.Empty<LockingProcess>();
            if (rc != 0 && rc != ERROR_MORE_DATA) return Array.Empty<LockingProcess>();

            var info = new RM_PROCESS_INFO[needed];
            have = needed;
            if (RmGetList(session, out needed, ref have, info, ref reason) != 0)
                return Array.Empty<LockingProcess>();

            var self = Environment.ProcessId;
            var result = new List<LockingProcess>();
            var seen = new HashSet<int>();
            for (var i = 0; i < have; i++)
            {
                var pid = info[i].Process.dwProcessId;
                if (pid <= 4 || (!includeSelf && pid == self) || !seen.Add(pid)) continue; // skip System/Idle, self, dupes
                if (info[i].ApplicationType == RM_APP_TYPE.RmCritical) continue;

                result.Add(new LockingProcess(pid, ResolveName(pid, info[i].strAppName)));
            }

            return result;
        }
        finally
        {
            RmEndSession(session);
        }
    }

    private static string ResolveName(int pid, string fallback)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return string.IsNullOrWhiteSpace(p.ProcessName) ? fallback : p.ProcessName;
        }
        catch
        {
            return string.IsNullOrWhiteSpace(fallback) ? $"pid {pid}" : fallback;
        }
    }

    private static List<string> ExpandToFiles(IReadOnlyList<string> paths, int maxFiles)
    {
        var files = new List<string>();
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            try
            {
                if (File.Exists(path))
                {
                    files.Add(path);
                }
                else if (Directory.Exists(path))
                {
                    foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                    {
                        if (f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                            || f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            files.Add(f);
                            if (files.Count >= maxFiles) return files;
                        }
                    }
                }
            }
            catch
            {
                // unreadable path - skip it
            }
            if (files.Count >= maxFiles) break;
        }

        return files;
    }

    // --- Restart Manager P/Invoke (rstrtmgr.dll) ---

    private const int ERROR_MORE_DATA = 234;
    private const int CCH_RM_MAX_APP_NAME = 255;
    private const int CCH_RM_MAX_SVC_NAME = 63;

    private enum RM_APP_TYPE
    {
        RmUnknownApp = 0, RmMainWindow = 1, RmOtherWindow = 2, RmService = 3,
        RmExplorer = 4, RmConsole = 5, RmCritical = 1000,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RM_UNIQUE_PROCESS
    {
        public int dwProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CCH_RM_MAX_APP_NAME + 1)]
        public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CCH_RM_MAX_SVC_NAME + 1)]
        public string strServiceShortName;
        public RM_APP_TYPE ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, string strSessionKey);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint pSessionHandle, uint nFiles, string[]? rgsFilenames,
        uint nApplications, RM_UNIQUE_PROCESS[]? rgApplications, uint nServices, string[]? rgsServiceNames);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint dwSessionHandle, out uint pnProcInfoNeeded, ref uint pnProcInfo,
        [In, Out] RM_PROCESS_INFO[]? rgAffectedApps, ref uint lpdwRebootReasons);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint pSessionHandle);
}
