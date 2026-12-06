using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Nucleus.Bridge.Contracts;

namespace Nucleus.Coop.Services.Library;

/// <summary>
/// Inspects locked folders using both the Windows Restart Manager API (<c>rstrtmgr.dll</c>) and a kernel handle scan
/// (<c>NtQuerySystemInformation(SystemExtendedHandleInformation)</c>) so both open file handles and open directory
/// handles (such as inherited working directories) are detected, then supports terminating those processes or
/// scheduling deletion on reboot.
/// </summary>
internal static class LockedFolderUnlocker
{
    private const int RmRebootReasonNone = 0;
    private const int ErrorMoreData = 234;
    private const uint MoveFileDelayUntilReboot = 0x4;

    private const int SystemExtendedHandleInformation = 64;
    private const uint StatusInfoLengthMismatch = 0xC0000004;
    private const uint ProcessDupHandle = 0x0040;
    private const uint DuplicateCloseSource = 0x00000001;
    private const uint FileTypeDisk = 0x0001;
    private const uint FileNameNormalized = 0x0;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileShareAll = 0x00000001 | 0x00000002 | 0x00000004;
    private const uint OpenExisting = 3;

    public static List<LockingProcess> FindLockingProcesses(string folderPath)
    {
        List<LockingProcess> result = new List<LockingProcess>();
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            return result;
        }

        HashSet<int> seen = new HashSet<int>();

        // 1. Fast path: Windows Restart Manager for open files inside the folder.
        TryFindViaRestartManager(folderPath, seen, result);

        // 2. Kernel handle scan: catches directory handles (e.g. inherited CWD / Explorer / Discord) and files RM misses.
        TryFindViaSystemHandles(folderPath, seen, result);

        return result;
    }

    private static void TryFindViaRestartManager(string folderPath, HashSet<int> seen, List<LockingProcess> result)
    {
        string[] files;
        try
        {
            files = Directory.GetFiles(folderPath, "*", SearchOption.AllDirectories).Take(256).ToArray();
        }
        catch
        {
            return;
        }

        if (files.Length == 0)
        {
            return;
        }

        uint handle;
        var sessionKey = new StringBuilder(Guid.NewGuid().ToString("N"), 64);
        if (RmStartSession(out handle, 0, sessionKey) != 0)
        {
            return;
        }

        try
        {
            if (RmRegisterResources(handle, (uint)files.Length, files, 0, null, 0, null) != 0)
            {
                return;
            }

            uint needed = 0;
            uint count = 0;
            uint rebootReasons = RmRebootReasonNone;
            int status = RmGetList(handle, out needed, ref count, null, ref rebootReasons);
            if (status != ErrorMoreData || needed == 0)
            {
                return;
            }

            RM_PROCESS_INFO[] infos = new RM_PROCESS_INFO[needed];
            count = needed;
            if (RmGetList(handle, out needed, ref count, infos, ref rebootReasons) != 0)
            {
                return;
            }

            for (int i = 0; i < count; i++)
            {
                int pid = infos[i].Process.dwProcessId;
                if (pid <= 0 || !seen.Add(pid))
                {
                    continue;
                }

                AddProcess(pid, infos[i].strAppName, result);
            }
        }
        finally
        {
            RmEndSession(handle);
        }
    }

    private static void TryFindViaSystemHandles(string folderPath, HashSet<int> seen, List<LockingProcess> result)
    {
        string targetNorm = NormalizeDosPath(Path.GetFullPath(folderPath));
        string targetPrefix = targetNorm + "\\";
        int selfPid = Process.GetCurrentProcess().Id;

        // Open a temporary handle to the target folder in our own process so we can learn the exact OS-specific File ObjectTypeIndex.
        IntPtr probeHandle = CreateFile(folderPath, 0, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
        if (probeHandle == IntPtr.Zero || probeHandle == new IntPtr(-1))
        {
            return;
        }

        IntPtr buffer = IntPtr.Zero;
        try
        {
            int size = 1024 * 1024;
            uint status;
            int returnLength;
            while (true)
            {
                buffer = Marshal.AllocHGlobal(size);
                status = NtQuerySystemInformation(SystemExtendedHandleInformation, buffer, size, out returnLength);
                if (status == StatusInfoLengthMismatch)
                {
                    Marshal.FreeHGlobal(buffer);
                    buffer = IntPtr.Zero;
                    size = Math.Max(size * 2, returnLength + 65536);
                    if (size > 128 * 1024 * 1024)
                    {
                        return;
                    }
                }
                else
                {
                    break;
                }
            }

            if (status != 0)
            {
                return;
            }

            long handleCount = Marshal.ReadIntPtr(buffer).ToInt64();
            int entryOffset = IntPtr.Size * 2; // NumberOfHandles + Reserved
            int entrySize = Marshal.SizeOf(typeof(SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX));
            long maxEntries = (size - entryOffset) / entrySize;
            if (handleCount < 0 || handleCount > maxEntries)
            {
                handleCount = Math.Max(0, maxEntries);
            }
            IntPtr basePtr = IntPtr.Add(buffer, entryOffset);

            // Pass 1: locate our probe handle to get the File ObjectTypeIndex on this Windows version.
            ushort fileTypeIndex = 0;
            bool foundType = false;
            for (long i = 0; i < handleCount; i++)
            {
                IntPtr ptr = new IntPtr(basePtr.ToInt64() + i * entrySize);
                SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX entry = Marshal.PtrToStructure<SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX>(ptr);
                if ((int)entry.UniqueProcessId.ToInt64() == selfPid && entry.HandleValue == probeHandle)
                {
                    fileTypeIndex = entry.ObjectTypeIndex;
                    foundType = true;
                    break;
                }
            }

            if (!foundType)
            {
                return;
            }

            // Group File handles by PID so we only OpenProcess once per PID.
            var handlesByPid = new Dictionary<int, List<IntPtr>>();
            for (long i = 0; i < handleCount; i++)
            {
                IntPtr ptr = new IntPtr(basePtr.ToInt64() + i * entrySize);
                SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX entry = Marshal.PtrToStructure<SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX>(ptr);
                if (entry.ObjectTypeIndex != fileTypeIndex)
                {
                    continue;
                }

                int pid = (int)entry.UniqueProcessId.ToInt64();
                if (pid <= 4 || pid == selfPid || seen.Contains(pid))
                {
                    continue;
                }

                if (!handlesByPid.TryGetValue(pid, out List<IntPtr>? list))
                {
                    list = new List<IntPtr>();
                    handlesByPid[pid] = list;
                }

                list.Add(entry.HandleValue);
            }

            IntPtr currentProc = GetCurrentProcess();
            var pathBuf = new StringBuilder(512);
            var sw = Stopwatch.StartNew();

            foreach (var kvp in handlesByPid)
            {
                if (sw.ElapsedMilliseconds > 4000)
                {
                    break;
                }

                int pid = kvp.Key;
                IntPtr procHandle = OpenProcess(ProcessDupHandle, false, pid);
                if (procHandle == IntPtr.Zero)
                {
                    continue;
                }

                try
                {
                    foreach (IntPtr remoteHandle in kvp.Value)
                    {
                        if (!DuplicateHandle(procHandle, remoteHandle, currentProc, out IntPtr dupHandle, 0, false, 0))
                        {
                            continue;
                        }

                        try
                        {
                            // Only query disk files/directories; skips named pipes/sockets that could block.
                            if (GetFileType(dupHandle) != FileTypeDisk)
                            {
                                continue;
                            }

                            pathBuf.Clear();
                            uint len = GetFinalPathNameByHandle(dupHandle, pathBuf, (uint)pathBuf.Capacity, FileNameNormalized);
                            if (len == 0 || len >= pathBuf.Capacity)
                            {
                                continue;
                            }

                            string resolved = NormalizeDosPath(pathBuf.ToString());
                            if (string.Equals(resolved, targetNorm, StringComparison.OrdinalIgnoreCase) ||
                                resolved.StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase))
                            {
                                if (seen.Add(pid))
                                {
                                    AddProcess(pid, null, result);
                                }
                                break;
                            }
                        }
                        finally
                        {
                            CloseHandle(dupHandle);
                        }
                    }
                }
                finally
                {
                    CloseHandle(procHandle);
                }
            }
        }
        catch
        {
            // Best-effort kernel handle scan
        }
        finally
        {
            CloseHandle(probeHandle);
            if (buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    private static string NormalizeDosPath(string path)
    {
        string p = path.Trim();
        if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            p = @"\\" + p.Substring(8);
        }
        else if (p.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase))
        {
            p = p.Substring(4);
        }

        return p.TrimEnd('\\', '/');
    }

    private static void AddProcess(int pid, string? appName, List<LockingProcess> result)
    {
        string processName = "";
        string resolvedAppName = appName ?? "";
        try
        {
            using Process p = Process.GetProcessById(pid);
            processName = p.ProcessName;
            if (string.IsNullOrWhiteSpace(resolvedAppName))
            {
                try
                {
                    string? desc = p.MainModule?.FileVersionInfo?.FileDescription;
                    resolvedAppName = !string.IsNullOrWhiteSpace(desc) ? desc! : processName;
                }
                catch
                {
                    resolvedAppName = processName;
                }
            }
        }
        catch
        {
        }

        result.Add(new LockingProcess
        {
            Pid = pid,
            ProcessName = processName,
            AppName = string.IsNullOrWhiteSpace(resolvedAppName) ? processName : resolvedAppName,
        });
    }

    /// <summary>
    /// Closes open file/directory handles referencing <paramref name="folderPath"/> inside other processes
    /// using <c>DuplicateHandle(DUPLICATE_CLOSE_SOURCE)</c> without terminating those processes.
    /// Returns the number of handles closed.
    /// </summary>
    public static int UnlockFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            return 0;
        }

        int closedCount = 0;
        string targetNorm = NormalizeDosPath(Path.GetFullPath(folderPath));
        string targetPrefix = targetNorm + "\\";
        int selfPid = Process.GetCurrentProcess().Id;

        IntPtr probeHandle = CreateFile(folderPath, 0, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
        if (probeHandle == IntPtr.Zero || probeHandle == new IntPtr(-1))
        {
            return 0;
        }

        IntPtr buffer = IntPtr.Zero;
        try
        {
            int size = 1024 * 1024;
            uint status;
            int returnLength;
            while (true)
            {
                buffer = Marshal.AllocHGlobal(size);
                status = NtQuerySystemInformation(SystemExtendedHandleInformation, buffer, size, out returnLength);
                if (status == StatusInfoLengthMismatch)
                {
                    Marshal.FreeHGlobal(buffer);
                    buffer = IntPtr.Zero;
                    size = Math.Max(size * 2, returnLength + 65536);
                    if (size > 128 * 1024 * 1024)
                    {
                        return 0;
                    }
                }
                else
                {
                    break;
                }
            }

            if (status != 0)
            {
                return 0;
            }

            long handleCount = Marshal.ReadIntPtr(buffer).ToInt64();
            int entryOffset = IntPtr.Size * 2;
            int entrySize = Marshal.SizeOf(typeof(SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX));
            long maxEntries = (size - entryOffset) / entrySize;
            if (handleCount < 0 || handleCount > maxEntries)
            {
                handleCount = Math.Max(0, maxEntries);
            }
            IntPtr basePtr = IntPtr.Add(buffer, entryOffset);

            ushort fileTypeIndex = 0;
            bool foundType = false;
            for (long i = 0; i < handleCount; i++)
            {
                IntPtr ptr = new IntPtr(basePtr.ToInt64() + i * entrySize);
                SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX entry = Marshal.PtrToStructure<SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX>(ptr);
                if ((int)entry.UniqueProcessId.ToInt64() == selfPid && entry.HandleValue == probeHandle)
                {
                    fileTypeIndex = entry.ObjectTypeIndex;
                    foundType = true;
                    break;
                }
            }

            if (!foundType)
            {
                return 0;
            }

            var handlesByPid = new Dictionary<int, List<IntPtr>>();
            for (long i = 0; i < handleCount; i++)
            {
                IntPtr ptr = new IntPtr(basePtr.ToInt64() + i * entrySize);
                SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX entry = Marshal.PtrToStructure<SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX>(ptr);
                if (entry.ObjectTypeIndex != fileTypeIndex)
                {
                    continue;
                }

                int pid = (int)entry.UniqueProcessId.ToInt64();
                if (pid <= 4 || pid == selfPid || IsProtectedSystemProcess(pid))
                {
                    continue;
                }

                if (!handlesByPid.TryGetValue(pid, out List<IntPtr>? list))
                {
                    list = new List<IntPtr>();
                    handlesByPid[pid] = list;
                }

                list.Add(entry.HandleValue);
            }

            IntPtr currentProc = GetCurrentProcess();
            var pathBuf = new StringBuilder(512);
            var sw = Stopwatch.StartNew();

            foreach (var kvp in handlesByPid)
            {
                if (sw.ElapsedMilliseconds > 5000)
                {
                    break;
                }

                IntPtr procHandle = OpenProcess(ProcessDupHandle, false, kvp.Key);
                if (procHandle == IntPtr.Zero)
                {
                    continue;
                }

                try
                {
                    foreach (IntPtr remoteHandle in kvp.Value)
                    {
                        if (!DuplicateHandle(procHandle, remoteHandle, currentProc, out IntPtr dupHandle, 0, false, 0))
                        {
                            continue;
                        }

                        bool matches = false;
                        try
                        {
                            if (GetFileType(dupHandle) == FileTypeDisk)
                            {
                                pathBuf.Clear();
                                uint len = GetFinalPathNameByHandle(dupHandle, pathBuf, (uint)pathBuf.Capacity, FileNameNormalized);
                                if (len > 0 && len < pathBuf.Capacity)
                                {
                                    string resolved = NormalizeDosPath(pathBuf.ToString());
                                    matches = string.Equals(resolved, targetNorm, StringComparison.OrdinalIgnoreCase) ||
                                              resolved.StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase);
                                }
                            }
                        }
                        finally
                        {
                            CloseHandle(dupHandle);
                        }

                        if (matches && DuplicateHandle(procHandle, remoteHandle, currentProc, out IntPtr closedDup, 0, false, DuplicateCloseSource))
                        {
                            if (closedDup != IntPtr.Zero)
                            {
                                CloseHandle(closedDup);
                            }
                            closedCount++;
                        }
                    }
                }
                finally
                {
                    CloseHandle(procHandle);
                }
            }
        }
        catch
        {
            // Best effort
        }
        finally
        {
            CloseHandle(probeHandle);
            if (buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        return closedCount;
    }

    private static readonly HashSet<string> ProtectedSystemProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon",
        "services", "lsass", "svchost", "dwm", "fontdrvhost", "Memory Compression",
    };

    private static bool IsProtectedSystemProcess(int pid)
    {
        if (pid <= 4 || pid == Process.GetCurrentProcess().Id)
        {
            return true;
        }

        try
        {
            using Process p = Process.GetProcessById(pid);
            return ProtectedSystemProcesses.Contains(p.ProcessName);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsAllowedManagedFolder(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return false;
        }

        try
        {
            string full = Path.GetFullPath(folderPath).TrimEnd('\\', '/');
            string contentRoot = Path.GetFullPath(Nucleus.Gaming.GameManager.Instance.GetAppContentPath()).TrimEnd('\\', '/');
            string savesRoot = Path.GetFullPath(Nucleus.Gaming.Globals.NucleusSavesRoot).TrimEnd('\\', '/');

            if (full.StartsWith(contentRoot + "\\", StringComparison.OrdinalIgnoreCase) ||
                full.StartsWith(savesRoot + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Also allow declared main-PC save/config folders for library games.
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string myDocuments = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            foreach (var entry in Nucleus.Gaming.GameManager.Instance.User?.Games ?? Enumerable.Empty<Nucleus.Gaming.Coop.UserGameInfo>())
            {
                var g = entry?.Game;
                if (g == null) continue;
                var resolved = GameMenuActions.ResolveSavePaths(g.UserProfileConfigPath, g.UserProfileSavePath, g.DocumentsConfigPath, g.DocumentsSavePath);
                string?[] candidates =
                {
                    !string.IsNullOrWhiteSpace(resolved.UserSave) ? Path.Combine(userProfile, resolved.UserSave!.TrimStart('\\', '/')) : null,
                    !string.IsNullOrWhiteSpace(resolved.UserConfig) ? Path.Combine(userProfile, resolved.UserConfig!.TrimStart('\\', '/')) : null,
                    !string.IsNullOrWhiteSpace(resolved.DocumentsSave) ? Path.Combine(myDocuments, resolved.DocumentsSave!.TrimStart('\\', '/')) : null,
                    !string.IsNullOrWhiteSpace(resolved.DocumentsConfig) ? Path.Combine(myDocuments, resolved.DocumentsConfig!.TrimStart('\\', '/')) : null,
                };
                foreach (string? c in candidates)
                {
                    if (!string.IsNullOrWhiteSpace(c))
                    {
                        string cf = Path.GetFullPath(c).TrimEnd('\\', '/');
                        if (string.Equals(full, cf, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    public static void KillProcess(int pid)
    {
        if (IsProtectedSystemProcess(pid))
        {
            throw new InvalidOperationException($"Refusing to terminate protected or self process (PID {pid}).");
        }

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
    private struct SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX
    {
        public IntPtr Object;
        public IntPtr UniqueProcessId;
        public IntPtr HandleValue;
        public uint GrantedAccess;
        public ushort CreatorBackTraceIndex;
        public ushort ObjectTypeIndex;
        public uint HandleAttributes;
        public uint Reserved;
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

    [DllImport("ntdll.dll")]
    private static extern uint NtQuerySystemInformation(int systemInformationClass, IntPtr systemInformation, int systemInformationLength, out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DuplicateHandle(IntPtr hSourceProcessHandle, IntPtr hSourceHandle, IntPtr hTargetProcessHandle, out IntPtr lpTargetHandle, uint dwDesiredAccess, bool bInheritHandle, uint dwOptions);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(IntPtr hFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(IntPtr hFile, StringBuilder lpszFilePath, uint cchFilePath, uint dwFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, StringBuilder strSessionKey);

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
