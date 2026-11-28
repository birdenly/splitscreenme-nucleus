using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Nucleus.Bridge.Contracts;

namespace Nucleus.Coop.Services.Library;

/// <summary>
/// Inspects locked folders using the Windows Restart Manager API (<c>rstrtmgr.dll</c>) to identify processes holding
/// open handles on files inside the folder, and supports terminating those processes or scheduling deletion on reboot.
/// </summary>
internal static class LockedFolderUnlocker
{
    private const int RmRebootReasonNone = 0;
    private const int ErrorMoreData = 234;
    private const uint MoveFileDelayUntilReboot = 0x4;

    public static List<LockingProcess> FindLockingProcesses(string folderPath)
    {
        List<LockingProcess> result = new List<LockingProcess>();
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            return result;
        }

        string[] files;
        try
        {
            files = Directory.GetFiles(folderPath, "*", SearchOption.AllDirectories).Take(256).ToArray();
        }
        catch
        {
            return result;
        }

        if (files.Length == 0)
        {
            return result;
        }

        uint handle;
        string sessionKey = Guid.NewGuid().ToString();
        if (RmStartSession(out handle, 0, sessionKey) != 0)
        {
            return result;
        }

        try
        {
            if (RmRegisterResources(handle, (uint)files.Length, files, 0, null, 0, null) != 0)
            {
                return result;
            }

            uint needed = 0;
            uint count = 0;
            uint rebootReasons = RmRebootReasonNone;
            int status = RmGetList(handle, out needed, ref count, null, ref rebootReasons);
            if (status != ErrorMoreData || needed == 0)
            {
                return result;
            }

            RM_PROCESS_INFO[] infos = new RM_PROCESS_INFO[needed];
            count = needed;
            if (RmGetList(handle, out needed, ref count, infos, ref rebootReasons) != 0)
            {
                return result;
            }

            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < count; i++)
            {
                int pid = infos[i].Process.dwProcessId;
                if (pid <= 0 || !seen.Add(pid))
                {
                    continue;
                }

                string processName = "";
                try
                {
                    using Process p = Process.GetProcessById(pid);
                    processName = p.ProcessName;
                }
                catch
                {
                }

                result.Add(new LockingProcess
                {
                    Pid = pid,
                    ProcessName = processName,
                    AppName = string.IsNullOrWhiteSpace(infos[i].strAppName) ? processName : infos[i].strAppName,
                });
            }
        }
        finally
        {
            RmEndSession(handle);
        }

        return result;
    }

    public static void KillProcess(int pid)
    {
        using Process proc = Process.GetProcessById(pid);
        proc.Kill();
        proc.WaitForExit(3000);
    }

    public static int ScheduleDeleteOnReboot(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            return 0;
        }

        int scheduled = 0;
        foreach (string file in Directory.GetFiles(folderPath, "*", SearchOption.AllDirectories))
        {
            if (MoveFileEx(file, null, MoveFileDelayUntilReboot))
            {
                scheduled++;
            }
        }

        foreach (string dir in Directory.GetDirectories(folderPath, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
        {
            if (MoveFileEx(dir, null, MoveFileDelayUntilReboot))
            {
                scheduled++;
            }
        }

        if (MoveFileEx(folderPath, null, MoveFileDelayUntilReboot))
        {
            scheduled++;
        }

        return scheduled;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RM_UNIQUE_PROCESS
    {
        public int dwProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    private enum RM_APP_TYPE
    {
        RmUnknownApp = 0,
        RmMainWindow = 1,
        RmOtherWindow = 2,
        RmService = 3,
        RmExplorer = 4,
        RmConsole = 5,
        RmCritical = 1000,
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string strServiceShortName;
        public RM_APP_TYPE ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, string strSessionKey);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint pSessionHandle);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(
        uint pSessionHandle,
        uint nFiles,
        string[] rgsFilenames,
        uint nApplications,
        RM_UNIQUE_PROCESS[]? rgApplications,
        uint nServices,
        string[]? rgsServiceNames);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmGetList(
        uint dwSessionHandle,
        out uint pnProcInfoNeeded,
        ref uint pnProcInfo,
        [In, Out] RM_PROCESS_INFO[]? rgAffectedApps,
        ref uint lpdwRebootReasons);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string lpExistingFileName, string? lpNewFileName, uint dwFlags);
}
