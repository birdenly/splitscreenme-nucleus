using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Nucleus.Bridge;
using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services.Library;
using Nucleus.Coop.Services.Startup;
using Nucleus.Gaming;
using Nucleus.Gaming.Cache;
using Nucleus.Gaming.Coop;
using Nucleus.Gaming.Localization;

namespace Nucleus.Coop.Services.Saves
{
    /// <summary>
    /// Dedicated save manager for all library games: lists per-player and main PC save folders,
    /// opens them in Explorer, deletes safely to Recycle Bin, and transfers/clones saves between players.
    /// </summary>
    public sealed class SavesService : ISavesService
    {
        public const string SystemProfileToken = "__system__";

        private static readonly HashSet<string> InternalFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "_Game Files Backup_",
            "_Save Transfer Backups_",
            "SteamBridge",
        };

        public SavesSnapshot List()
        {
            string savesRoot = Globals.NucleusSavesRoot;
            List<string> knownPlayers = DiscoverKnownPlayers(savesRoot);
            var bins = new GameMenuActions.RecycleBins();
            var snapshot = new SavesSnapshot
            {
                SavesRoot = savesRoot,
                KnownPlayers = knownPlayers,
            };

            List<UserGameInfo>? userGames = GameManager.Instance?.User?.Games;
            if (userGames == null)
            {
                return snapshot;
            }

            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string myDocuments = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

            foreach (UserGameInfo entry in userGames.OrderBy(g => g?.Game?.GameName ?? "", StringComparer.OrdinalIgnoreCase))
            {
                GenericGameInfo? game = entry?.Game;
                if (game == null || string.IsNullOrWhiteSpace(game.GUID))
                {
                    continue;
                }

                GameMenuActions.SavePaths paths = GameMenuActions.ResolveSavePaths(
                    game.UserProfileConfigPath,
                    game.UserProfileSavePath,
                    game.DocumentsConfigPath,
                    game.DocumentsSavePath);

                string? steamAppId = IsNumericAppId(game.SteamID) ? game.SteamID.Trim() : null;

                var info = new GameSavesInfo
                {
                    GameId = game.GUID,
                    GameName = string.IsNullOrWhiteSpace(game.GameName) ? game.GUID : game.GameName,
                    SteamAppId = steamAppId,
                    UserSavePath = string.IsNullOrWhiteSpace(paths.UserSave) ? null : paths.UserSave.TrimStart('\\', '/'),
                    DocumentsSavePath = string.IsNullOrWhiteSpace(paths.DocumentsSave) ? null : paths.DocumentsSave.TrimStart('\\', '/'),
                };

                string? userConfigPath = string.IsNullOrWhiteSpace(paths.UserConfig) ? null : paths.UserConfig.TrimStart('\\', '/');
                string? documentsConfigPath = string.IsNullOrWhiteSpace(paths.DocumentsConfig) ? null : paths.DocumentsConfig.TrimStart('\\', '/');

                var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // 1. Real Windows user profile saves/configs (main PC).
                if (!string.IsNullOrWhiteSpace(info.UserSavePath) && !string.IsNullOrWhiteSpace(userProfile))
                {
                    TryAddSlot(info.Slots, seenPaths, Path.Combine(userProfile, info.UserSavePath), "", isSystem: true, kind: "userProfile", bins);
                }

                if (!string.IsNullOrWhiteSpace(info.DocumentsSavePath) && !string.IsNullOrWhiteSpace(myDocuments))
                {
                    TryAddSlot(info.Slots, seenPaths, Path.Combine(myDocuments, info.DocumentsSavePath), "", isSystem: true, kind: "documents", bins);
                }

                if (!string.IsNullOrWhiteSpace(userConfigPath) && !string.IsNullOrWhiteSpace(userProfile))
                {
                    TryAddSlot(info.Slots, seenPaths, Path.Combine(userProfile, userConfigPath), "", isSystem: true, kind: "userConfig", bins);
                }

                if (!string.IsNullOrWhiteSpace(documentsConfigPath) && !string.IsNullOrWhiteSpace(myDocuments))
                {
                    TryAddSlot(info.Slots, seenPaths, Path.Combine(myDocuments, documentsConfigPath), "", isSystem: true, kind: "documentsConfig", bins);
                }

                // 2. Per-player Nucleus save/config folders under Globals.NucleusSavesRoot.
                if (Directory.Exists(savesRoot))
                {
                    foreach (string player in knownPlayers)
                    {
                        string playerRoot = Path.Combine(savesRoot, player);
                        if (!Directory.Exists(playerRoot))
                        {
                            continue;
                        }

                        if (!string.IsNullOrWhiteSpace(info.UserSavePath))
                        {
                            TryAddSlot(info.Slots, seenPaths, Path.Combine(playerRoot, info.UserSavePath), player, isSystem: false, kind: "userProfile", bins);
                        }

                        if (!string.IsNullOrWhiteSpace(info.DocumentsSavePath))
                        {
                            TryAddSlot(info.Slots, seenPaths, Path.Combine(playerRoot, "Documents", info.DocumentsSavePath), player, isSystem: false, kind: "documents", bins);
                        }

                        if (!string.IsNullOrWhiteSpace(userConfigPath))
                        {
                            TryAddSlot(info.Slots, seenPaths, Path.Combine(playerRoot, userConfigPath), player, isSystem: false, kind: "userConfig", bins);
                        }

                        if (!string.IsNullOrWhiteSpace(documentsConfigPath))
                        {
                            TryAddSlot(info.Slots, seenPaths, Path.Combine(playerRoot, "Documents", documentsConfigPath), player, isSystem: false, kind: "documentsConfig", bins);
                        }

                        if (!string.IsNullOrWhiteSpace(steamAppId))
                        {
                            string goldbergPath = Path.Combine(playerRoot, "AppData", "Roaming", "Goldberg SteamEmu Saves", steamAppId);
                            TryAddSlot(info.Slots, seenPaths, goldbergPath, player, isSystem: false, kind: "goldberg", bins);

                            string gsePath = Path.Combine(playerRoot, "AppData", "Roaming", "GSE Saves", steamAppId);
                            TryAddSlot(info.Slots, seenPaths, gsePath, player, isSystem: false, kind: "gse", bins);
                        }
                    }
                }

                // Include games that have any existing save/config slots OR declare a save/config path in the handler.
                if (info.Slots.Count > 0 || !string.IsNullOrWhiteSpace(info.UserSavePath) || !string.IsNullOrWhiteSpace(info.DocumentsSavePath) || !string.IsNullOrWhiteSpace(userConfigPath) || !string.IsNullOrWhiteSpace(documentsConfigPath))
                {
                    snapshot.Games.Add(info);
                }
            }

            return snapshot;
        }

        public void OpenFolder(SavePathRequest request)
        {
            string path = RequireKnownSavePath(request?.Path);
            if (!Directory.Exists(path))
            {
                throw new BridgeException(BridgeErrorKind.NotFound, I18n.T("host.library.errors.folderGone"), new { path });
            }

            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
        }

        public async Task<SavesSnapshot> DeleteFolderAsync(SavePathRequest request)
        {
            RefuseDuringSession();
            string path = RequireKnownSavePath(request?.Path);
            if (!Directory.Exists(path))
            {
                throw new BridgeException(BridgeErrorKind.NotFound, I18n.T("host.library.errors.folderGone"), new { path });
            }

            try
            {
                await UserDataDeletion.DeleteAsync(path, DeleteMode.RecycleBin).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                List<LockingProcess> lockingProcesses = LockedFolderUnlocker.FindLockingProcesses(path);
                throw new BridgeException(
                    BridgeErrorKind.Conflict,
                    I18n.T("host.library.errors.deleteFailed", new { folder = path, error = e.Message }),
                    new { reason = "filesLocked", path, lockingProcesses });
            }

            return List();
        }

        public SavesSnapshot TransferSave(TransferSaveRequest request)
        {
            RefuseDuringSession();

            if (request == null || string.IsNullOrWhiteSpace(request.GameId) || string.IsNullOrWhiteSpace(request.SourcePath) || string.IsNullOrWhiteSpace(request.TargetPlayer))
            {
                throw new BridgeException(BridgeErrorKind.InvalidParams, "GameId, SourcePath, and TargetPlayer are required.");
            }

            UserGameInfo? entry = GameManager.Instance?.User?.Games?.FirstOrDefault(g =>
                string.Equals(g?.Game?.GUID, request.GameId, StringComparison.OrdinalIgnoreCase));
            if (entry?.Game == null)
            {
                throw new BridgeException(BridgeErrorKind.NotFound, I18n.T("host.library.errors.handlerNotFound"), new { gameId = request.GameId });
            }

            string sourcePath = RequireKnownSavePath(request.SourcePath, entry.Game);
            if (!Directory.Exists(sourcePath))
            {
                throw new BridgeException(BridgeErrorKind.NotFound, I18n.T("host.library.errors.folderGone"), new { path = sourcePath });
            }

            string targetPath = ResolveTargetPath(entry.Game, request.Kind, request.TargetPlayer.Trim());
            string fullSource = Path.GetFullPath(sourcePath).TrimEnd('\\', '/');
            string fullTarget = Path.GetFullPath(targetPath).TrimEnd('\\', '/');

            if (string.Equals(fullSource, fullTarget, StringComparison.OrdinalIgnoreCase) ||
                fullTarget.StartsWith(fullSource + "\\", StringComparison.OrdinalIgnoreCase) ||
                fullSource.StartsWith(fullTarget + "\\", StringComparison.OrdinalIgnoreCase))
            {
                throw new BridgeException(BridgeErrorKind.Conflict, I18n.T("saves.errors.sameFolder"), new { reason = "sameFolder" });
            }

            try
            {
                if (request.BackupDestination && Directory.Exists(fullTarget) && Directory.EnumerateFileSystemEntries(fullTarget).Any())
                {
                    string safeTarget = SanitizeName(request.TargetPlayer == SystemProfileToken ? "MainPC" : request.TargetPlayer);
                    string backupDir = Path.Combine(
                        Globals.NucleusSavesRoot,
                        "_Save Transfer Backups_",
                        SanitizeName(entry.Game.GUID),
                        $"{safeTarget}_{DateTime.Now:yyyyMMdd-HHmmss}");
                    CopyDirectory(fullTarget, backupDir);
                }

                // Clear destination before copying so stale multi-file saves from another player are not merged.
                if (Directory.Exists(fullTarget))
                {
                    ClearDirectoryContents(fullTarget);
                }
                else
                {
                    Directory.CreateDirectory(fullTarget);
                }

                CopyDirectory(fullSource, fullTarget);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                throw new BridgeException(BridgeErrorKind.Conflict, I18n.T("saves.errors.transferFailed", new { error = e.Message }), new { reason = "transferFailed" });
            }

            return List();
        }

        private static void ClearDirectoryContents(string directory)
        {
            foreach (string file in Directory.GetFiles(directory))
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
            }

            foreach (string subDir in Directory.GetDirectories(directory))
            {
                FileAttributes attrs = File.GetAttributes(subDir);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
                    Directory.Delete(subDir, false);
                }
                else
                {
                    ClearDirectoryContents(subDir);
                    Directory.Delete(subDir, false);
                }
            }
        }

        private string RequireKnownSavePath(string? rawPath, GenericGameInfo? scopedGame = null)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                throw new BridgeException(BridgeErrorKind.InvalidParams, "Path is required.");
            }

            string normalized = Path.GetFullPath(rawPath).TrimEnd('\\', '/');
            IEnumerable<GenericGameInfo> games = scopedGame != null
                ? new[] { scopedGame }
                : (GameManager.Instance?.User?.Games ?? new List<UserGameInfo>())
                    .Where(g => g?.Game != null)
                    .Select(g => g.Game);

            bool valid = games.Any(game => MatchesDeclaredGamePath(game, normalized));

            if (!valid)
            {
                throw new BridgeException(BridgeErrorKind.NotFound, I18n.T("host.library.errors.folderGone"), new { path = normalized });
            }

            return normalized;
        }

        private static bool MatchesDeclaredGamePath(GenericGameInfo game, string normalizedTarget)
        {
            GameMenuActions.SavePaths paths = GameMenuActions.ResolveSavePaths(
                game.UserProfileConfigPath,
                game.UserProfileSavePath,
                game.DocumentsConfigPath,
                game.DocumentsSavePath);

            string? userSave = string.IsNullOrWhiteSpace(paths.UserSave) ? null : paths.UserSave.TrimStart('\\', '/');
            string? documentsSave = string.IsNullOrWhiteSpace(paths.DocumentsSave) ? null : paths.DocumentsSave.TrimStart('\\', '/');
            string? userConfig = string.IsNullOrWhiteSpace(paths.UserConfig) ? null : paths.UserConfig.TrimStart('\\', '/');
            string? documentsConfig = string.IsNullOrWhiteSpace(paths.DocumentsConfig) ? null : paths.DocumentsConfig.TrimStart('\\', '/');
            string? steamAppId = string.IsNullOrWhiteSpace(game.SteamID) ? null : game.SteamID.Trim();

            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string myDocuments = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string savesRoot = Globals.NucleusSavesRoot;

            bool Matches(string baseDir, string? rel)
            {
                if (string.IsNullOrWhiteSpace(baseDir) || string.IsNullOrWhiteSpace(rel))
                {
                    return false;
                }
                try
                {
                    string full = Path.GetFullPath(Path.Combine(baseDir, rel)).TrimEnd('\\', '/');
                    return string.Equals(full, normalizedTarget, StringComparison.OrdinalIgnoreCase);
                }
                catch
                {
                    return false;
                }
            }

            if (Matches(userProfile, userSave) || Matches(myDocuments, documentsSave) ||
                Matches(userProfile, userConfig) || Matches(myDocuments, documentsConfig))
            {
                return true;
            }

            if (Directory.Exists(savesRoot))
            {
                foreach (string playerDir in Directory.EnumerateDirectories(savesRoot))
                {
                    if (Matches(playerDir, userSave) ||
                        (documentsSave != null && Matches(Path.Combine(playerDir, "Documents"), documentsSave)) ||
                        Matches(playerDir, userConfig) ||
                        (documentsConfig != null && Matches(Path.Combine(playerDir, "Documents"), documentsConfig)))
                    {
                        return true;
                    }

                    if (!string.IsNullOrWhiteSpace(steamAppId))
                    {
                        if (Matches(Path.Combine(playerDir, "AppData", "Roaming", "Goldberg SteamEmu Saves"), steamAppId) ||
                            Matches(Path.Combine(playerDir, "AppData", "Roaming", "GSE Saves"), steamAppId))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static string ResolveTargetPath(GenericGameInfo game, string kind, string targetPlayer)
        {
            GameMenuActions.SavePaths paths = GameMenuActions.ResolveSavePaths(
                game.UserProfileConfigPath,
                game.UserProfileSavePath,
                game.DocumentsConfigPath,
                game.DocumentsSavePath);

            bool toSystem = string.Equals(targetPlayer, SystemProfileToken, StringComparison.OrdinalIgnoreCase);

            if (!toSystem && (targetPlayer.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || targetPlayer.Contains("..")))
            {
                throw new BridgeException(BridgeErrorKind.InvalidParams, "Invalid target player name.");
            }

            switch (kind)
            {
                case "userProfile":
                    if (string.IsNullOrWhiteSpace(paths.UserSave))
                    {
                        throw new BridgeException(BridgeErrorKind.InvalidParams, "This game does not define a user profile save path.");
                    }
                    string userSuffix = paths.UserSave.TrimStart('\\', '/');
                    return toSystem
                        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), userSuffix)
                        : Path.Combine(Globals.NucleusSavesRoot, targetPlayer, userSuffix);

                case "documents":
                    if (string.IsNullOrWhiteSpace(paths.DocumentsSave))
                    {
                        throw new BridgeException(BridgeErrorKind.InvalidParams, "This game does not define a Documents save path.");
                    }
                    string docsSuffix = paths.DocumentsSave.TrimStart('\\', '/');
                    return toSystem
                        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), docsSuffix)
                        : Path.Combine(Globals.NucleusSavesRoot, targetPlayer, "Documents", docsSuffix);

                case "userConfig":
                    if (string.IsNullOrWhiteSpace(paths.UserConfig))
                    {
                        throw new BridgeException(BridgeErrorKind.InvalidParams, "This game does not define a user profile config/save path.");
                    }
                    string userConfigSuffix = paths.UserConfig.TrimStart('\\', '/');
                    return toSystem
                        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), userConfigSuffix)
                        : Path.Combine(Globals.NucleusSavesRoot, targetPlayer, userConfigSuffix);

                case "documentsConfig":
                    if (string.IsNullOrWhiteSpace(paths.DocumentsConfig))
                    {
                        throw new BridgeException(BridgeErrorKind.InvalidParams, "This game does not define a Documents config/save path.");
                    }
                    string docsConfigSuffix = paths.DocumentsConfig.TrimStart('\\', '/');
                    return toSystem
                        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), docsConfigSuffix)
                        : Path.Combine(Globals.NucleusSavesRoot, targetPlayer, "Documents", docsConfigSuffix);

                case "goldberg":
                    if (toSystem || !IsNumericAppId(game.SteamID))
                    {
                        throw new BridgeException(BridgeErrorKind.InvalidParams, "Goldberg saves can only be transferred between Nucleus players.");
                    }
                    return Path.Combine(Globals.NucleusSavesRoot, targetPlayer, "AppData", "Roaming", "Goldberg SteamEmu Saves", game.SteamID.Trim());

                case "gse":
                    if (toSystem || !IsNumericAppId(game.SteamID))
                    {
                        throw new BridgeException(BridgeErrorKind.InvalidParams, "GSE saves can only be transferred between Nucleus players.");
                    }
                    return Path.Combine(Globals.NucleusSavesRoot, targetPlayer, "AppData", "Roaming", "GSE Saves", game.SteamID.Trim());

                default:
                    throw new BridgeException(BridgeErrorKind.InvalidParams, $"Unknown save kind '{kind}'.");
            }
        }

        private static List<string> DiscoverKnownPlayers(string savesRoot)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ordered = new List<string>();

            void AddPlayer(string? name)
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    return;
                }

                string trimmed = name.Trim();
                if (InternalFolders.Contains(trimmed) || !set.Add(trimmed))
                {
                    return;
                }

                ordered.Add(trimmed);
            }

            // Configured player nicknames from PlayersIdentityCache (Player1..Player8).
            try
            {
                for (int i = 0; i < 8; i++)
                {
                    string? nick = PlayersIdentityCache.GetNicknameAt(i);
                    if (!string.IsNullOrWhiteSpace(nick))
                    {
                        AddPlayer(nick);
                    }
                }
            }
            catch
            {
                // Best effort
            }

            // Existing player folders under Globals.NucleusSavesRoot.
            if (Directory.Exists(savesRoot))
            {
                try
                {
                    foreach (string dir in Directory.GetDirectories(savesRoot))
                    {
                        AddPlayer(Path.GetFileName(dir));
                    }
                }
                catch
                {
                    // Best effort
                }
            }

            if (ordered.Count == 0)
            {
                AddPlayer("Player1");
                AddPlayer("Player2");
            }

            return ordered;
        }

        private static void TryAddSlot(
            List<SaveSlotInfo> slots,
            HashSet<string> seenPaths,
            string path,
            string playerName,
            bool isSystem,
            string kind,
            GameMenuActions.RecycleBins bins)
        {
            try
            {
                if (!Directory.Exists(path))
                {
                    return;
                }

                string full = Path.GetFullPath(path).TrimEnd('\\', '/');
                if (!seenPaths.Add(full))
                {
                    return;
                }

                int fileCount = 0;
                long sizeBytes = 0;
                DateTime? newestUtc = null;

                foreach (string file in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        var fi = new FileInfo(file);
                        fileCount++;
                        sizeBytes += fi.Length;
                        DateTime utc = fi.LastWriteTimeUtc;
                        if (!newestUtc.HasValue || utc > newestUtc.Value)
                        {
                            newestUtc = utc;
                        }
                    }
                    catch
                    {
                        // Ignore unreadable file
                    }
                }

                slots.Add(new SaveSlotInfo
                {
                    Id = full,
                    PlayerName = playerName,
                    IsSystemProfile = isSystem,
                    Kind = kind,
                    Path = full,
                    FileCount = fileCount,
                    SizeBytes = sizeBytes,
                    LastModifiedUtc = newestUtc?.ToString("O"),
                    RecycleBin = bins.Has(full),
                });
            }
            catch
            {
                // Ignore inaccessible path
            }
        }

        private static void CopyDirectory(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);

            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string destFile = Path.Combine(destDir, Path.GetFileName(file));
                File.Copy(file, destFile, overwrite: true);
            }

            foreach (string subDir in Directory.GetDirectories(sourceDir))
            {
                string destSub = Path.Combine(destDir, Path.GetFileName(subDir));
                CopyDirectory(subDir, destSub);
            }
        }

        private static bool IsNumericAppId(string? id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return false;
            }

            string trimmed = id.Trim();
            for (int i = 0; i < trimmed.Length; i++)
            {
                if (!char.IsDigit(trimmed[i]))
                {
                    return false;
                }
            }

            return trimmed.Length > 0 && trimmed != "0";
        }

        private static string SanitizeName(string name)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            char[] chars = name.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
            return new string(chars);
        }

        private static void RefuseDuringSession()
        {
            if (NucleusCore.SessionRunning)
            {
                throw new BridgeException(BridgeErrorKind.Conflict, I18n.T("host.library.errors.sessionRunning"), new { reason = "sessionRunning" });
            }
        }
    }
}
