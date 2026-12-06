using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Nucleus.Bridge;
using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services.Startup;
using Nucleus.Gaming;
using Nucleus.Gaming.Coop;
using Nucleus.Gaming.Localization;

namespace Nucleus.Coop.Services.Settings;

/// <summary>
/// Exports and imports Nucleus user data (<c>Settings.ini</c>, handlers, saved profiles, game list, game folders,
/// and custom covers) as a portable <c>.zip</c> archive for backup and PC transfer.
/// </summary>
internal static class BackupTransfer
{
    private static readonly string[] RootFiles =
    {
        "Settings.ini",
        "userprofile.json",
        "userGameDirectories.json",
        "bin/userprofile.json",
        "bin/userGameDirectories.json",
    };

    private static readonly string[] RootFolders =
    {
        "handlers",
        "game profiles",
        "mappings",
        "gui/covers",
        "gui/icons",
        "gui/screenshots",
        "utils/User",
    };

    public static async Task<BackupResult> ExportAsync(NucleusCore core, CancellationToken cancellationToken)
    {
        using SaveFileDialog dialog = new SaveFileDialog
        {
            Title = "Export Nucleus Co-op Backup",
            Filter = "Zip archive (*.zip)|*.zip",
            FileName = $"Nucleus-Backup-{DateTime.Now:yyyyMMdd}.zip",
        };

        if (dialog.ShowDialog() != DialogResult.OK || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return new BackupResult { Cancelled = true };
        }

        string archivePath = dialog.FileName;
        string root = InstallPaths.Root;
        string userSavesRoot = Globals.NucleusSavesRoot;

        return await Task.Run(() =>
        {
            string tempZip = archivePath + ".tmp";
            if (File.Exists(tempZip))
            {
                File.Delete(tempZip);
            }

            string fullTargetZip = Path.GetFullPath(archivePath);
            string fullTempZip = Path.GetFullPath(tempZip);
            core.Events.Emit(new BackupProgress { Operation = "export", Done = 0, Total = 0 });

            var entries = new List<(string FilePath, string EntryName)>();
            foreach (string fileName in RootFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string full = Path.Combine(root, fileName);
                if (File.Exists(full))
                {
                    entries.Add((full, fileName));
                }
            }

            foreach (string folderName in RootFolders)
            {
                CollectDirectoryFiles(Path.Combine(root, folderName), root, folderName, fullTargetZip, fullTempZip, entries, cancellationToken);
            }

            if (Directory.Exists(userSavesRoot))
            {
                CollectDirectoryFiles(userSavesRoot, userSavesRoot, "user-saves", fullTargetZip, fullTempZip, entries, cancellationToken);
            }

            int total = entries.Count;
            int done = 0;
            int added = 0;
            Stopwatch clock = Stopwatch.StartNew();
            long lastEmitMs = -100;
            core.Events.Emit(new BackupProgress { Operation = "export", Done = 0, Total = total });

            try
            {
                using (ZipArchive archive = ZipFile.Open(tempZip, ZipArchiveMode.Create))
                {
                    foreach ((string filePath, string entryName) in entries)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (AddFileToZip(archive, filePath, entryName))
                        {
                            added++;
                        }

                        done++;
                        if (done == total || clock.ElapsedMilliseconds - lastEmitMs >= 100)
                        {
                            lastEmitMs = clock.ElapsedMilliseconds;
                            core.Events.Emit(new BackupProgress { Operation = "export", Done = done, Total = total });
                        }
                    }
                }

                if (File.Exists(archivePath))
                {
                    File.Delete(archivePath);
                }
                File.Move(tempZip, archivePath);
            }
            catch (OperationCanceledException)
            {
                CleanupTemp(tempZip);
                throw;
            }
            catch (Exception e)
            {
                ServiceLog.Error("backup export failed", e);
                CleanupTemp(tempZip);
                throw;
            }

            return new BackupResult
            {
                Cancelled = false,
                ArchivePath = archivePath,
                FileCount = added,
            };
        }, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<BackupResult> ImportAsync(NucleusCore core, CancellationToken cancellationToken)
    {
        if (NucleusCore.SessionRunning)
        {
            throw new BridgeException(BridgeErrorKind.Conflict, I18n.T("host.library.errors.sessionRunning"), new { reason = "sessionRunning" });
        }

        using OpenFileDialog dialog = new OpenFileDialog
        {
            Title = "Import Nucleus Co-op Backup",
            Filter = "Zip archive (*.zip)|*.zip",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog() != DialogResult.OK || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return new BackupResult { Cancelled = true };
        }

        string archivePath = dialog.FileName;
        string root = Path.GetFullPath(InstallPaths.Root);
        string rootWithSep = root.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        string userSavesRoot = Path.GetFullPath(Globals.NucleusSavesRoot);
        string userSavesWithSep = userSavesRoot.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;

        int count = await Task.Run(() =>
        {
            using ZipArchive archive = ZipFile.OpenRead(archivePath);
            int total = archive.Entries.Count(e => !string.IsNullOrEmpty(e.Name));
            int done = 0;
            int extracted = 0;
            Stopwatch clock = Stopwatch.StartNew();
            long lastEmitMs = -100;
            core.Events.Emit(new BackupProgress { Operation = "import", Done = 0, Total = total });

            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(entry.Name))
                {
                    continue;
                }

                string normalizedEntry = entry.FullName.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                if (!IsAllowedBackupEntry(normalizedEntry))
                {
                    ServiceLog.Warn($"backup import rejected disallowed path '{entry.FullName}'");
                    done++;
                    continue;
                }

                string target;
                string allowedPrefix;
                if (normalizedEntry.StartsWith("user-saves" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    string subPath = normalizedEntry.Substring("user-saves".Length + 1);
                    target = Path.GetFullPath(Path.Combine(userSavesRoot, subPath));
                    allowedPrefix = userSavesWithSep;
                }
                else
                {
                    target = Path.GetFullPath(Path.Combine(root, normalizedEntry));
                    allowedPrefix = rootWithSep;
                }

                if (target.StartsWith(allowedPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        string? dir = Path.GetDirectoryName(target);
                        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                        {
                            Directory.CreateDirectory(dir);
                        }

                        entry.ExtractToFile(target, overwrite: true);
                        extracted++;
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is PathTooLongException)
                    {
                        ServiceLog.Warn($"backup import skipped '{entry.FullName}'", e);
                    }
                }

                done++;
                if (done == total || clock.ElapsedMilliseconds - lastEmitMs >= 100)
                {
                    lastEmitMs = clock.ElapsedMilliseconds;
                    core.Events.Emit(new BackupProgress { Operation = "import", Done = done, Total = total });
                }
            }

            return extracted;
        }, cancellationToken);

        try
        {
            GameManager.Instance?.ReloadUserProfile();
        }
        catch (Exception ex)
        {
            ServiceLog.Warn("backup import: failed to reload userprofile.json after extraction", ex);
        }

        core.Notifier.Everything();

        List<string> missing = new List<string>();
        IEnumerable<UserGameInfo>? games = GameManager.Instance?.User?.Games;
        if (games != null)
        {
            foreach (UserGameInfo g in games)
            {
                if (!string.IsNullOrWhiteSpace(g.ExePath) && !File.Exists(g.ExePath))
                {
                    missing.Add($"{g.Game?.GameName ?? g.GameGuid}: {g.ExePath}");
                }
            }
        }

        return new BackupResult
        {
            Cancelled = false,
            ArchivePath = archivePath,
            FileCount = count,
            MissingGameExecutables = missing.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        };
    }

    private static bool IsAllowedBackupEntry(string normalizedEntry)
    {
        if (string.IsNullOrWhiteSpace(normalizedEntry))
        {
            return false;
        }

        if (normalizedEntry.StartsWith("user-saves" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (string allowedFile in RootFiles)
        {
            string normFile = allowedFile.Replace('/', Path.DirectorySeparatorChar);
            if (string.Equals(normalizedEntry, normFile, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (string allowedFolder in RootFolders)
        {
            string normPrefix = allowedFolder.Replace('/', Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (normalizedEntry.StartsWith(normPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void CleanupTemp(string tempZip)
    {
        try
        {
            if (File.Exists(tempZip))
            {
                File.Delete(tempZip);
            }
        }
        catch
        {
            // Ignore cleanup failure.
        }
    }

    private static bool AddFileToZip(ZipArchive archive, string filePath, string entryName)
    {
        try
        {
            ZipArchiveEntry entry = archive.CreateEntry(entryName, CompressionLevel.Fastest);
            using FileStream source = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using Stream dest = entry.Open();
            source.CopyTo(dest);
            return true;
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is PathTooLongException)
        {
            ServiceLog.Warn($"backup skipped '{filePath}'", e);
            return false;
        }
    }

    private static void CollectDirectoryFiles(
        string folderPath,
        string basePath,
        string entryPrefix,
        string fullTargetZip,
        string fullTempZip,
        List<(string FilePath, string EntryName)> entries,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(folderPath))
        {
            return;
        }

        string normalizedBase = basePath.TrimEnd('\\', '/');
        bool prefixReplacesBase = string.Equals(folderPath.TrimEnd('\\', '/'), normalizedBase, StringComparison.OrdinalIgnoreCase);

        var queue = new Queue<string>();
        queue.Enqueue(folderPath);
        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string current = queue.Dequeue();
            try
            {
                foreach (string file in Directory.EnumerateFiles(current))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string full = Path.GetFullPath(file);
                    if (string.Equals(full, fullTargetZip, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(full, fullTempZip, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string rel = file.Substring(normalizedBase.Length + 1).Replace('\\', '/');
                    string entryName = prefixReplacesBase ? $"{entryPrefix}/{rel}" : rel;
                    entries.Add((file, entryName));
                }

                foreach (string child in Directory.EnumerateDirectories(current))
                {
                    var info = new DirectoryInfo(child);
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }

                    queue.Enqueue(child);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is PathTooLongException)
            {
                ServiceLog.Warn($"backup skipped folder '{current}'", e);
            }
        }
    }
}
