using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Nucleus.Gaming.App.Settings;
using Nucleus.Gaming.Coop;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Nucleus.Gaming.Tools.Steam
{
    /// <summary>
    /// Coordinates the optional NucleusSteamBridge helper process for Steam playtime tracking,
    /// automatic Goldberg achievement schema generation, persistent per-player achievement saves,
    /// local Steam ownership checks, and opt-in real-time achievement unlocking for Player 1.
    /// Compatible with both original Goldberg Steam Emulator and gbe_fork.
    /// </summary>
    public static class SteamBridgeManager
    {
        /// <summary>Achievement summary entry for the Steam Bridge UI.</summary>
        public sealed class AchievementRecord
        {
            public string Id { get; set; }
            public string Name { get; set; }
            public bool Unlocked { get; set; }
        }

        private sealed class PlayerWatch
        {
            public int PlayerIndex;
            public string Nickname;
            public string InstanceDllFolder;
            public string AppDataProgressPath;
            public string PersistentProgressPath;
            public HashSet<string> KnownEarned = new HashSet<string>(StringComparer.Ordinal);
            public List<string> CachedLocalProgressFiles = new List<string>();
            public DateTime NextLocalScanUtc = DateTime.MinValue;
        }

        private static readonly object SyncLock = new object();
        private static readonly object ReadyEventLock = new object();
        private static Process bridgeProcess;
        private static StreamWriter bridgeStdin;
        private static Timer pollTimer;
        private static ManualResetEventSlim readyEvent;
        private static string startupError;
        private static int syncedUnlockCount;
        private static readonly List<PlayerWatch> watchers = new List<PlayerWatch>();
        private static readonly HashSet<string> sentToSteam = new HashSet<string>(StringComparer.Ordinal);
        private static Action<string> activeLog;

        /// <summary>Set by the --steam-bridge CLI switch for the current launch.</summary>
        public static bool CliForceEnabled { get; set; }

        /// <summary>True when Steam Bridge is enabled globally in settings or forced via --steam-bridge CLI.</summary>
        public static bool EnabledForSession => App_Misc.SteamBridge || CliForceEnabled;

        /// <summary>True while NucleusSteamBridge is actively connected to Steam for the current session.</summary>
        public static bool IsActive { get; private set; }

        /// <summary>Steam AppID of the active bridge session.</summary>
        public static string ActiveAppId { get; private set; }

        /// <summary>Path to the generated Goldberg-compatible achievements schema JSON.</summary>
        public static string SchemaPath { get; private set; }

        public static bool HasValidSteamAppId(GenericGameInfo game)
        {
            if (game == null || string.IsNullOrWhiteSpace(game.SteamID))
            {
                return false;
            }

            return uint.TryParse(game.SteamID.Trim(), out uint appId) && appId > 0;
        }

        public static bool IsSteamRunning()
        {
            try
            {
                Process[] steamProcs = Process.GetProcessesByName("steam");
                bool anyRunning = steamProcs.Length > 0;
                foreach (Process p in steamProcs)
                {
                    p.Dispose();
                }

                if (anyRunning)
                {
                    return true;
                }
            }
            catch
            {
            }

            try
            {
                object pidObj = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess", "pid", 0);
                if (pidObj is int pid && pid > 0)
                {
                    using (Process p = Process.GetProcessById(pid))
                    {
                        return !p.HasExited;
                    }
                }
            }
            catch
            {
            }

            return false;
        }

        public static string GetSteamInstallPath()
        {
            try
            {
                string path = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
                if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                {
                    return path.Replace('/', '\\');
                }

                path = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
                if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                {
                    return path.Replace('/', '\\');
                }

                path = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath", null) as string;
                if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                {
                    return path.Replace('/', '\\');
                }
            }
            catch
            {
            }

            return null;
        }

        /// <summary>
        /// Checks offline whether the given numeric Steam AppID is present in any local Steam library
        /// (libraryfolders.vdf or appmanifest_&lt;AppID&gt;.acf). Prevents Steam license errors on non-Steam copies.
        /// </summary>
        public static bool IsAppOwnedInLocalSteam(string appId)
        {
            if (string.IsNullOrWhiteSpace(appId) || !uint.TryParse(appId.Trim(), out uint id) || id == 0)
            {
                return false;
            }

            string cleanId = id.ToString();
            string steamPath = GetSteamInstallPath();
            if (string.IsNullOrEmpty(steamPath))
            {
                return false;
            }

            HashSet<string> libraryRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steamPath };
            string vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");

            if (File.Exists(vdfPath))
            {
                try
                {
                    string vdf = File.ReadAllText(vdfPath, Encoding.UTF8);

                    if (Regex.IsMatch(vdf, $"\"{Regex.Escape(cleanId)}\"\\s+\"\\d+\""))
                    {
                        return true;
                    }

                    foreach (Match m in Regex.Matches(vdf, "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase))
                    {
                        string libPath = m.Groups[1].Value.Replace(@"\\", @"\").Replace('/', '\\');
                        if (!string.IsNullOrWhiteSpace(libPath) && Directory.Exists(libPath))
                        {
                            libraryRoots.Add(libPath);
                        }
                    }
                }
                catch
                {
                }
            }

            string manifestName = $"appmanifest_{cleanId}.acf";
            foreach (string lib in libraryRoots)
            {
                try
                {
                    if (File.Exists(Path.Combine(lib, "steamapps", manifestName)))
                    {
                        return true;
                    }
                }
                catch
                {
                }
            }

            return false;
        }

        public static (bool hasSchema, List<AchievementRecord> items) ReadAchievementsForApp(string appId)
        {
            List<AchievementRecord> results = new List<AchievementRecord>();
            if (string.IsNullOrWhiteSpace(appId))
            {
                return (false, results);
            }

            string cleanId = appId.Trim();
            HashSet<string> localEarned = new HashSet<string>(StringComparer.Ordinal);

            string bridgeDir = Path.Combine(Globals.NucleusSavesRoot, "SteamBridge", cleanId);
            if (Directory.Exists(bridgeDir))
            {
                try
                {
                    foreach (string playerDir in Directory.EnumerateDirectories(bridgeDir))
                    {
                        JObject progress = TryReadProgressObject(Path.Combine(playerDir, "achievements.json"));
                        if (progress == null) continue;
                        foreach (JProperty prop in progress.Properties())
                        {
                            if (IsEarnedEntry(prop.Value))
                            {
                                localEarned.Add(prop.Name);
                            }
                        }
                    }
                }
                catch
                {
                }
            }

            if (Directory.Exists(Globals.NucleusSavesRoot))
            {
                try
                {
                    foreach (string playerDir in Directory.EnumerateDirectories(Globals.NucleusSavesRoot))
                    {
                        foreach (string emuFolder in new[] { "Goldberg SteamEmu Saves", "GSE Saves" })
                        {
                            string gbFile = Path.Combine(playerDir, "AppData", "Roaming", emuFolder, cleanId, "achievements.json");
                            JObject progress = TryReadProgressObject(gbFile);
                            if (progress == null) continue;
                            foreach (JProperty prop in progress.Properties())
                            {
                                if (IsEarnedEntry(prop.Value))
                                {
                                    localEarned.Add(prop.Name);
                                }
                            }
                        }
                    }
                }
                catch
                {
                }
            }

            string schemaPath = Path.Combine(bridgeDir, "achievements_schema.json");
            bool hasSchema = false;
            HashSet<string> seenIds = new HashSet<string>(StringComparer.Ordinal);

            if (File.Exists(schemaPath))
            {
                try
                {
                    string text = File.ReadAllText(schemaPath, Encoding.UTF8).TrimStart();
                    if (text.StartsWith("[", StringComparison.Ordinal))
                    {
                        JArray arr = JArray.Parse(text);
                        hasSchema = true;
                        foreach (JToken token in arr)
                        {
                            if (!(token is JObject obj)) continue;
                            string id = obj["name"]?.Value<string>();
                            if (string.IsNullOrWhiteSpace(id) || !seenIds.Add(id)) continue;
                            string display = obj["displayName"]?.Value<string>();
                            bool steamUnlocked = obj["unlocked"] != null && obj["unlocked"].Value<bool>();
                            results.Add(new AchievementRecord
                            {
                                Id = id,
                                Name = string.IsNullOrWhiteSpace(display) ? id : display,
                                Unlocked = steamUnlocked || localEarned.Contains(id)
                            });
                        }
                    }
                }
                catch
                {
                }
            }

            foreach (string id in localEarned)
            {
                if (seenIds.Add(id))
                {
                    results.Add(new AchievementRecord
                    {
                        Id = id,
                        Name = id,
                        Unlocked = true
                    });
                }
            }

            return (hasSchema, results);
        }

        public static bool SyncAchievementsFromSteam(GenericGameInfo game, string originalGameRoot, out string error)
        {
            error = null;

            if (!HasValidSteamAppId(game))
            {
                error = "Handler does not define a valid numeric Steam AppID.";
                return false;
            }

            if (!IsSteamRunning())
            {
                error = "Steam must be open to sync achievements.";
                return false;
            }

            string appId = game.SteamID.Trim();
            if (!IsAppOwnedInLocalSteam(appId))
            {
                error = $"AppID {appId} was not found in your local Steam library.";
                return false;
            }

            if (!TryFindOriginalSteamApiDll(originalGameRoot, out string origDll, out bool is64Bit))
            {
                error = "Original steam_api(64).dll was not found in the game folder.";
                return false;
            }

            string helperName = is64Bit ? "NucleusSteamBridge64.exe" : "NucleusSteamBridge32.exe";
            string helperPath = Path.Combine(Globals.NucleusInstallRoot, "utils", "SteamBridge", helperName);
            if (!File.Exists(helperPath))
            {
                error = $"Helper not found: {helperName}.";
                return false;
            }

            string bridgeSaveRoot = Path.Combine(Globals.NucleusSavesRoot, "SteamBridge", appId);
            Directory.CreateDirectory(bridgeSaveRoot);
            string schemaOut = Path.Combine(bridgeSaveRoot, "achievements_schema.json");

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = helperPath,
                    Arguments = $"--appid {appId} --dll \"{origDll}\" --schema-out \"{schemaOut}\" --dump-only",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                using (Process proc = Process.Start(psi))
                {
                    if (proc == null)
                    {
                        error = "Failed to launch NucleusSteamBridge.";
                        return false;
                    }

                    var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                    var stderrTask = proc.StandardError.ReadToEndAsync();
                    if (!proc.WaitForExit(6000))
                    {
                        try { proc.Kill(); } catch { }
                        error = "Timed out waiting for Steam.";
                        return false;
                    }

                    string stdout = stdoutTask.Wait(1000) ? stdoutTask.Result : string.Empty;
                    try { stderrTask.Wait(500); } catch { }

                    if (proc.ExitCode != 0)
                    {
                        string errLine = stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                            .FirstOrDefault(l => l.StartsWith("ERROR:", StringComparison.Ordinal));
                        error = errLine != null ? errLine.Substring("ERROR:".Length).Trim() : $"Steam Bridge exited with code {proc.ExitCode}.";
                        return false;
                    }

                    return true;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static bool TryFindOriginalSteamApiDll(string originalGameRoot, out string dllPath, out bool is64Bit)
        {
            dllPath = null;
            is64Bit = true;

            if (string.IsNullOrWhiteSpace(originalGameRoot) || !Directory.Exists(originalGameRoot))
            {
                return false;
            }

            return TryFindSteamApiInTree(originalGameRoot, out dllPath, out is64Bit);
        }

        private static bool TryFindSteamApiInTree(string rootDir, out string dllPath, out bool is64Bit)
        {
            dllPath = null;
            is64Bit = true;

            string top64 = Path.Combine(rootDir, "steam_api64.dll");
            if (File.Exists(top64))
            {
                dllPath = top64;
                is64Bit = true;
                return true;
            }

            string top32 = Path.Combine(rootDir, "steam_api.dll");
            if (File.Exists(top32))
            {
                dllPath = top32;
                is64Bit = false;
                return true;
            }

            try
            {
                string found32 = null;
                Queue<string> queue = new Queue<string>();
                foreach (string sub in Directory.EnumerateDirectories(rootDir))
                {
                    queue.Enqueue(sub);
                }

                while (queue.Count > 0)
                {
                    string dir = queue.Dequeue();
                    string p64 = Path.Combine(dir, "steam_api64.dll");
                    if (File.Exists(p64))
                    {
                        dllPath = p64;
                        is64Bit = true;
                        return true;
                    }

                    if (found32 == null)
                    {
                        string p32 = Path.Combine(dir, "steam_api.dll");
                        if (File.Exists(p32))
                        {
                            found32 = p32;
                        }
                    }

                    try
                    {
                        foreach (string sub in Directory.EnumerateDirectories(dir))
                        {
                            queue.Enqueue(sub);
                        }
                    }
                    catch
                    {
                    }
                }

                if (found32 != null)
                {
                    dllPath = found32;
                    is64Bit = false;
                    return true;
                }
            }
            catch
            {
            }

            return false;
        }

        public static bool StartSession(GenericGameInfo game, string originalGameRoot, Action<string> log)
        {
            lock (SyncLock)
            {
                if (!EnabledForSession)
                {
                    return false;
                }

                StopSessionInternal(log);

                if (!HasValidSteamAppId(game))
                {
                    log?.Invoke("[SteamBridge] Skipped: handler does not define a valid numeric SteamID.");
                    return false;
                }

                if (!IsSteamRunning())
                {
                    log?.Invoke("[SteamBridge] Skipped: Steam client is not running.");
                    return false;
                }

                string appId = game.SteamID.Trim();
                if (!IsAppOwnedInLocalSteam(appId))
                {
                    log?.Invoke($"[SteamBridge] Skipped: AppID {appId} was not found in your local Steam library.");
                    return false;
                }

                if (!TryFindOriginalSteamApiDll(originalGameRoot, out string origDll, out bool is64Bit))
                {
                    log?.Invoke($"[SteamBridge] Skipped: no original steam_api(64).dll found in '{originalGameRoot}'.");
                    return false;
                }

                string helperName = is64Bit ? "NucleusSteamBridge64.exe" : "NucleusSteamBridge32.exe";
                string helperPath = Path.Combine(Globals.NucleusInstallRoot, "utils", "SteamBridge", helperName);
                if (!File.Exists(helperPath))
                {
                    log?.Invoke($"[SteamBridge] Helper executable not found: '{helperPath}'.");
                    return false;
                }

                string bridgeSaveRoot = Path.Combine(Globals.NucleusSavesRoot, "SteamBridge", appId);
                Directory.CreateDirectory(bridgeSaveRoot);
                string schemaOut = Path.Combine(bridgeSaveRoot, "achievements_schema.json");

                activeLog = log;
                ActiveAppId = appId;
                SchemaPath = schemaOut;
                startupError = null;
                syncedUnlockCount = 0;
                watchers.Clear();
                sentToSteam.Clear();
                readyEvent = new ManualResetEventSlim(false);

                string args = $"--appid {appId} --dll \"{origDll}\" --schema-out \"{schemaOut}\" --parent-pid {Process.GetCurrentProcess().Id} --sync-achievements";
                log?.Invoke($"[SteamBridge] Starting {helperName} for AppID {appId} (DLL: {origDll})");

                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo
                    {
                        FileName = helperPath,
                        Arguments = args,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardInput = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        StandardErrorEncoding = Encoding.UTF8
                    };

                    Process proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                    proc.OutputDataReceived += OnBridgeOutput;
                    proc.ErrorDataReceived += (s, e) =>
                    {
                        if (!string.IsNullOrWhiteSpace(e.Data))
                        {
                            activeLog?.Invoke("[SteamBridge][stderr] " + e.Data);
                        }
                    };
                    proc.Exited += (s, e) =>
                    {
                        lock (ReadyEventLock)
                        {
                            try { readyEvent?.Set(); } catch (ObjectDisposedException) { }
                        }
                    };

                    if (!proc.Start())
                    {
                        log?.Invoke("[SteamBridge] Failed to start helper process.");
                        return false;
                    }

                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();

                    bridgeProcess = proc;
                    bridgeStdin = proc.StandardInput;

                    bool signaled = readyEvent.Wait(4500);
                    if (!signaled || proc.HasExited || !string.IsNullOrEmpty(startupError))
                    {
                        log?.Invoke($"[SteamBridge] Startup failed: {startupError ?? (proc.HasExited ? $"exited with code {proc.ExitCode}" : "timed out waiting for SteamAPI_Init")}");
                        StopSessionInternal(log);
                        return false;
                    }

                    IsActive = true;
                    pollTimer = new Timer(_ => PollSafe(), null, 2000, 2000);
                    log?.Invoke($"[SteamBridge] Connected to Steam for AppID {appId}. Playtime & Achievement sync active.");
                    return true;
                }
                catch (Exception ex)
                {
                    log?.Invoke("[SteamBridge] Failed to launch bridge: " + ex.Message);
                    StopSessionInternal(log);
                    return false;
                }
            }
        }

        public static void EnsureInstancePreparedFromFolder(
            string instanceRoot,
            int playerIndex,
            PlayerInfo player,
            GenericGameInfo game,
            Action<string> log)
        {
            lock (SyncLock)
            {
                if (!IsActive || string.IsNullOrEmpty(ActiveAppId) || game == null || player == null)
                {
                    return;
                }

                if (watchers.Any(w => w.PlayerIndex == playerIndex))
                {
                    return;
                }

                if (string.IsNullOrWhiteSpace(instanceRoot) || !Directory.Exists(instanceRoot))
                {
                    return;
                }

                string foundSettingsDir = null;
                string foundDllDir = null;

                try
                {
                    foundSettingsDir = Directory.EnumerateDirectories(instanceRoot, "steam_settings", SearchOption.AllDirectories)
                        .FirstOrDefault()
                        ?? Directory.EnumerateDirectories(instanceRoot, "settings", SearchOption.AllDirectories)
                            .FirstOrDefault(d => File.Exists(Path.Combine(d, "account_name.txt")) || File.Exists(Path.Combine(d, "user_steam_id.txt")) || File.Exists(Path.Combine(d, "configs.user.ini")));

                    if (!string.IsNullOrEmpty(foundSettingsDir))
                    {
                        foundDllDir = Path.GetDirectoryName(foundSettingsDir);
                    }
                    else if (TryFindSteamApiInTree(instanceRoot, out string dllPath, out _))
                    {
                        foundDllDir = Path.GetDirectoryName(dllPath);
                        foundSettingsDir = Path.Combine(foundDllDir, "steam_settings");
                    }
                }
                catch
                {
                }

                if (string.IsNullOrEmpty(foundDllDir))
                {
                    foundDllDir = instanceRoot;
                }

                PrepareGoldbergInstance(foundDllDir, foundSettingsDir, playerIndex, player, game, log);
            }
        }

        public static void PrepareGoldbergInstance(
            string instanceSteamDllFolder,
            string instanceSteamSettingsFolder,
            int playerIndex,
            PlayerInfo player,
            GenericGameInfo game,
            Action<string> log)
        {
            lock (SyncLock)
            {
                if (!IsActive || string.IsNullOrEmpty(ActiveAppId) || game == null || player == null)
                {
                    return;
                }

                if (!string.IsNullOrEmpty(SchemaPath) && File.Exists(SchemaPath))
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(instanceSteamSettingsFolder))
                        {
                            Directory.CreateDirectory(instanceSteamSettingsFolder);
                            string targetSchema = Path.Combine(instanceSteamSettingsFolder, "achievements.json");
                            if (!File.Exists(targetSchema))
                            {
                                File.Copy(SchemaPath, targetSchema, overwrite: false);
                                log?.Invoke($"[SteamBridge] Copied achievement schema to '{targetSchema}'");
                            }
                        }

                        if (!string.IsNullOrEmpty(instanceSteamDllFolder))
                        {
                            string steamSettingsDir = Path.Combine(instanceSteamDllFolder, "steam_settings");
                            if (Directory.Exists(steamSettingsDir))
                            {
                                string targetSchema2 = Path.Combine(steamSettingsDir, "achievements.json");
                                if (!File.Exists(targetSchema2))
                                {
                                    File.Copy(SchemaPath, targetSchema2, overwrite: false);
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        log?.Invoke("[SteamBridge] Warning copying achievement schema: " + ex.Message);
                    }
                }

                string safeNick = SanitizeFolderName(string.IsNullOrWhiteSpace(player.Nickname) ? $"Player{playerIndex + 1}" : player.Nickname);
                string persistentDir = Path.Combine(Globals.NucleusSavesRoot, "SteamBridge", ActiveAppId, safeNick);
                Directory.CreateDirectory(persistentDir);
                string persistentPath = Path.Combine(persistentDir, "achievements.json");

                string appDataRoot = game.UseNucleusEnvironment
                    ? Path.Combine(Globals.NucleusSavesRoot, player.Nickname ?? safeNick, "AppData", "Roaming", "Goldberg SteamEmu Saves", ActiveAppId)
                    : Path.Combine(Globals.UserEnvironmentRoot, "AppData", "Roaming", "Goldberg SteamEmu Saves", ActiveAppId);
                string appDataProgressPath = Path.Combine(appDataRoot, "achievements.json");

                string gseAppDataRoot = game.UseNucleusEnvironment
                    ? Path.Combine(Globals.NucleusSavesRoot, player.Nickname ?? safeNick, "AppData", "Roaming", "GSE Saves", ActiveAppId)
                    : Path.Combine(Globals.UserEnvironmentRoot, "AppData", "Roaming", "GSE Saves", ActiveAppId);
                string gseProgressPath = Path.Combine(gseAppDataRoot, "achievements.json");

                if (File.Exists(persistentPath))
                {
                    try
                    {
                        string preloadTarget = game.GoldbergNoLocalSave
                            ? appDataProgressPath
                            : Path.Combine(instanceSteamDllFolder ?? "", "settings", ActiveAppId, "achievements.json");

                        if (!string.IsNullOrEmpty(preloadTarget) && !File.Exists(preloadTarget))
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(preloadTarget));
                            File.Copy(persistentPath, preloadTarget, overwrite: false);
                            log?.Invoke($"[SteamBridge] Pre-loaded saved achievements for {safeNick} into '{preloadTarget}'");
                        }

                        if (!File.Exists(gseProgressPath))
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(gseProgressPath));
                            File.Copy(persistentPath, gseProgressPath, overwrite: false);
                        }
                    }
                    catch (Exception ex)
                    {
                        log?.Invoke("[SteamBridge] Warning pre-loading achievements: " + ex.Message);
                    }
                }

                PlayerWatch existing = watchers.FirstOrDefault(w => w.PlayerIndex == playerIndex);
                if (existing == null)
                {
                    PlayerWatch watch = new PlayerWatch
                    {
                        PlayerIndex = playerIndex,
                        Nickname = safeNick,
                        InstanceDllFolder = instanceSteamDllFolder,
                        AppDataProgressPath = appDataProgressPath,
                        PersistentProgressPath = persistentPath
                    };

                    JObject saved = TryReadProgressObject(persistentPath);
                    if (saved != null)
                    {
                        foreach (JProperty prop in saved.Properties())
                        {
                            if (IsEarnedEntry(prop.Value))
                            {
                                watch.KnownEarned.Add(prop.Name);
                            }
                        }
                    }

                    watchers.Add(watch);
                }
            }
        }

        public static void StopSession(Action<string> log)
        {
            lock (SyncLock)
            {
                StopSessionInternal(log);
            }
        }

        private static void StopSessionInternal(Action<string> log)
        {
            try
            {
                pollTimer?.Dispose();
                pollTimer = null;

                if (IsActive)
                {
                    PollAllPlayers(log ?? activeLog);
                }

                if (bridgeProcess != null)
                {
                    try
                    {
                        if (!bridgeProcess.HasExited)
                        {
                            try
                            {
                                bridgeStdin?.WriteLine("QUIT");
                                bridgeStdin?.Flush();
                            }
                            catch
                            {
                            }

                            if (!bridgeProcess.WaitForExit(2000))
                            {
                                bridgeProcess.Kill();
                            }
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        try { bridgeStdin?.Dispose(); } catch { }
                        try { bridgeProcess.Dispose(); } catch { }
                        bridgeStdin = null;
                        bridgeProcess = null;
                    }

                    (log ?? activeLog)?.Invoke($"[SteamBridge] Session stopped for AppID {ActiveAppId} (achievements synced to Steam: {syncedUnlockCount}).");
                }
            }
            finally
            {
                IsActive = false;
                ActiveAppId = null;
                SchemaPath = null;
                watchers.Clear();
                sentToSteam.Clear();
                lock (ReadyEventLock)
                {
                    try { readyEvent?.Dispose(); } catch { }
                    readyEvent = null;
                }
                activeLog = null;
            }
        }

        private static void OnBridgeOutput(object sender, DataReceivedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(e.Data))
            {
                return;
            }

            string line = e.Data.Trim();
            if (line == "READY")
            {
                lock (ReadyEventLock)
                {
                    try { readyEvent?.Set(); } catch (ObjectDisposedException) { }
                }
            }
            else if (line.StartsWith("ERROR:", StringComparison.Ordinal))
            {
                startupError = line.Substring("ERROR:".Length).Trim();
                lock (ReadyEventLock)
                {
                    try { readyEvent?.Set(); } catch (ObjectDisposedException) { }
                }
            }
            else if (line.StartsWith("SCHEMA_READY ", StringComparison.Ordinal))
            {
                activeLog?.Invoke($"[SteamBridge] Exported Steam achievement schema ({line.Substring("SCHEMA_READY ".Length)} achievements).");
            }
            else if (line == "SCHEMA_UNAVAILABLE")
            {
                activeLog?.Invoke("[SteamBridge] Achievement schema unavailable from this game's steam_api DLL (playtime sync still active).");
            }
            else if (line.StartsWith("UNLOCKED ", StringComparison.Ordinal))
            {
                syncedUnlockCount++;
                activeLog?.Invoke($"[SteamBridge] Synced achievement to Steam: {line.Substring("UNLOCKED ".Length)}");
            }
            else if (line.StartsWith("ALREADY ", StringComparison.Ordinal))
            {
                activeLog?.Invoke($"[SteamBridge] Achievement already unlocked on Steam: {line.Substring("ALREADY ".Length)}");
            }
            else if (line.StartsWith("FAILED ", StringComparison.Ordinal))
            {
                activeLog?.Invoke($"[SteamBridge] Failed to sync achievement to Steam: {line.Substring("FAILED ".Length)}");
            }
        }

        private static void PollSafe()
        {
            if (!Monitor.TryEnter(SyncLock))
            {
                return;
            }

            try
            {
                if (!IsActive)
                {
                    return;
                }

                PollAllPlayers(activeLog);
            }
            catch
            {
            }
            finally
            {
                Monitor.Exit(SyncLock);
            }
        }

        private static void PollAllPlayers(Action<string> log)
        {
            if (watchers.Count == 0 || string.IsNullOrEmpty(ActiveAppId))
            {
                return;
            }

            foreach (PlayerWatch watch in watchers)
            {
                List<string> candidates = FindCandidateProgressFiles(watch, ActiveAppId);
                if (candidates.Count == 0)
                {
                    continue;
                }

                JObject merged = TryReadProgressObject(watch.PersistentProgressPath) ?? new JObject();
                bool changed = false;

                foreach (string file in candidates)
                {
                    JObject current = TryReadProgressObject(file);
                    if (current == null)
                    {
                        continue;
                    }

                    foreach (JProperty prop in current.Properties())
                    {
                        if (!IsEarnedEntry(prop.Value))
                        {
                            continue;
                        }

                        if (!merged.TryGetValue(prop.Name, out JToken existingVal) || !IsEarnedEntry(existingVal))
                        {
                            merged[prop.Name] = prop.Value.DeepClone();
                            changed = true;
                        }

                        if (watch.KnownEarned.Add(prop.Name))
                        {
                            log?.Invoke($"[SteamBridge] Player {watch.PlayerIndex + 1} ({watch.Nickname}) earned achievement: {prop.Name}");
                            if (watch.PlayerIndex == 0)
                            {
                                SendUnlockToSteam(prop.Name);
                            }
                        }
                    }
                }

                if (changed)
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(watch.PersistentProgressPath));
                        File.WriteAllText(watch.PersistentProgressPath, merged.ToString(Formatting.Indented), Encoding.UTF8);
                    }
                    catch (Exception ex)
                    {
                        log?.Invoke($"[SteamBridge] Warning saving persistent achievements for {watch.Nickname}: {ex.Message}");
                    }
                }
            }
        }

        private static void SendUnlockToSteam(string achievementId)
        {
            if (string.IsNullOrWhiteSpace(achievementId) || !sentToSteam.Add(achievementId))
            {
                return;
            }

            try
            {
                if (bridgeProcess != null && !bridgeProcess.HasExited && bridgeStdin != null)
                {
                    bridgeStdin.WriteLine("UNLOCK " + achievementId);
                    bridgeStdin.Flush();
                }
            }
            catch
            {
            }
        }

        private static List<string> FindCandidateProgressFiles(PlayerWatch watch, string appId)
        {
            List<string> results = new List<string>();

            if (!string.IsNullOrEmpty(watch.AppDataProgressPath))
            {
                if (File.Exists(watch.AppDataProgressPath))
                {
                    results.Add(watch.AppDataProgressPath);
                }

                string gseAlt = watch.AppDataProgressPath.Replace("Goldberg SteamEmu Saves", "GSE Saves");
                if (!string.Equals(gseAlt, watch.AppDataProgressPath, StringComparison.OrdinalIgnoreCase) && File.Exists(gseAlt))
                {
                    results.Add(gseAlt);
                }
            }

            if (!string.IsNullOrEmpty(watch.InstanceDllFolder) && Directory.Exists(watch.InstanceDllFolder))
            {
                if (watch.CachedLocalProgressFiles.Count > 0)
                {
                    foreach (string cached in watch.CachedLocalProgressFiles)
                    {
                        if (File.Exists(cached) && !results.Contains(cached))
                        {
                            results.Add(cached);
                        }
                    }
                }

                DateTime now = DateTime.UtcNow;
                if (watch.CachedLocalProgressFiles.Count == 0 && now >= watch.NextLocalScanUtc)
                {
                    watch.NextLocalScanUtc = now.AddSeconds(15);
                    List<string> discovered = ScanSteamSubdirsForProgress(watch.InstanceDllFolder, appId);
                    if (discovered.Count > 0)
                    {
                        watch.CachedLocalProgressFiles = discovered;
                        foreach (string file in discovered)
                        {
                            if (!results.Contains(file))
                            {
                                results.Add(file);
                            }
                        }
                    }
                }
            }

            return results;
        }

        private static readonly string[] SteamSubdirKeywords =
        {
            "steam", "gse", "goldberg", "sse", "emu", "save", "settings"
        };

        private static List<string> ScanSteamSubdirsForProgress(string rootDir, string appId)
        {
            List<string> found = new List<string>();
            try
            {
                // Priority 1: if local_save.txt exists beside steam_api(64).dll, check the exact directory it points to
                // (an empty local_save.txt saves directly under <dllFolder>/<appId>/achievements.json).
                string localSaveTxt = Path.Combine(rootDir, "local_save.txt");
                if (File.Exists(localSaveTxt))
                {
                    try
                    {
                        string customDir = File.ReadAllText(localSaveTxt, Encoding.UTF8).Trim().Trim('\\', '/');
                        if (!string.IsNullOrEmpty(customDir))
                        {
                            string customCandidate = Path.Combine(rootDir, customDir, appId, "achievements.json");
                            if (File.Exists(customCandidate))
                            {
                                found.Add(customCandidate);
                                return found;
                            }
                        }
                    }
                    catch
                    {
                    }
                }

                // Direct paths when local_save.txt is empty or uses the default local_save folder.
                string[] directCandidates =
                {
                    Path.Combine(rootDir, appId, "achievements.json"),
                    Path.Combine(rootDir, "local_save", appId, "achievements.json"),
                };
                foreach (string direct in directCandidates)
                {
                    if (File.Exists(direct) && !found.Contains(direct))
                    {
                        found.Add(direct);
                    }
                }
                if (found.Count > 0)
                {
                    return found;
                }

                // Priority 2: shallow walk (max depth 2) limited to Steam/emulator/save subdirectories next to steam_api(64).dll.
                Queue<Tuple<string, int>> queue = new Queue<Tuple<string, int>>();
                foreach (string sub in Directory.EnumerateDirectories(rootDir))
                {
                    string name = Path.GetFileName(sub);
                    if (string.IsNullOrEmpty(name))
                    {
                        continue;
                    }

                    bool relevant = string.Equals(name, appId, StringComparison.OrdinalIgnoreCase);
                    if (!relevant)
                    {
                        for (int k = 0; k < SteamSubdirKeywords.Length; k++)
                        {
                            if (name.IndexOf(SteamSubdirKeywords[k], StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                relevant = true;
                                break;
                            }
                        }
                    }

                    if (relevant)
                    {
                        queue.Enqueue(Tuple.Create(sub, 1));
                    }
                }

                while (queue.Count > 0)
                {
                    var item = queue.Dequeue();
                    string dir = item.Item1;
                    int depth = item.Item2;

                    string candidate = Path.Combine(dir, "achievements.json");
                    if (File.Exists(candidate) && string.Equals(Path.GetFileName(dir), appId, StringComparison.OrdinalIgnoreCase))
                    {
                        found.Add(candidate);
                    }

                    string nested = Path.Combine(dir, appId, "achievements.json");
                    if (File.Exists(nested) && !found.Contains(nested))
                    {
                        found.Add(nested);
                    }

                    if (depth < 2)
                    {
                        try
                        {
                            foreach (string child in Directory.EnumerateDirectories(dir))
                            {
                                queue.Enqueue(Tuple.Create(child, depth + 1));
                            }
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch
            {
            }

            return found;
        }

        private static JObject TryReadProgressObject(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return null;
            }

            try
            {
                string text = File.ReadAllText(path, Encoding.UTF8).TrimStart();
                if (!text.StartsWith("{", StringComparison.Ordinal))
                {
                    return null;
                }

                return JObject.Parse(text);
            }
            catch
            {
                return null;
            }
        }

        private static bool IsEarnedEntry(JToken token)
        {
            if (token is JObject obj && obj["earned"] != null)
            {
                return obj["earned"].Value<bool>();
            }

            return false;
        }

        private static string SanitizeFolderName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "Player";
            }

            char[] invalid = Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder(name.Length);
            foreach (char c in name.Trim())
            {
                sb.Append(invalid.Contains(c) ? '_' : c);
            }

            string clean = sb.ToString().Trim('.', ' ');
            return string.IsNullOrEmpty(clean) ? "Player" : clean;
        }
    }
}
