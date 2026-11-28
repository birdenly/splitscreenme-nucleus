using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows.Forms;
using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services.Startup;
using Nucleus.Gaming;
using Nucleus.Gaming.Coop;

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
        "gui",
    };

    public static BackupResult Export(NucleusCore core)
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

        string root = InstallPaths.Root;
        string tempZip = dialog.FileName + ".tmp";
        if (File.Exists(tempZip))
        {
            File.Delete(tempZip);
        }

        int count = 0;
        using (ZipArchive archive = ZipFile.Open(tempZip, ZipArchiveMode.Create))
        {
            foreach (string fileName in RootFiles)
            {
                string full = Path.Combine(root, fileName);
                if (File.Exists(full))
                {
                    archive.CreateEntryFromFile(full, fileName, CompressionLevel.Optimal);
                    count++;
                }
            }

            foreach (string folderName in RootFolders)
            {
                count += AddDirectoryToZip(archive, Path.Combine(root, folderName), root, folderName);
            }

            string userSavesRoot = Path.Combine(Globals.UserEnvironmentRoot, "NucleusCoop");
            if (Directory.Exists(userSavesRoot))
            {
                count += AddDirectoryToZip(archive, userSavesRoot, userSavesRoot, "user-saves");
            }

            string docsSavesRoot = Path.Combine(Globals.UserDocumentsRoot, "NucleusCoop");
            if (Directory.Exists(docsSavesRoot) && !string.Equals(docsSavesRoot, userSavesRoot, StringComparison.OrdinalIgnoreCase))
            {
                count += AddDirectoryToZip(archive, docsSavesRoot, docsSavesRoot, "documents-saves");
            }
        }

        if (File.Exists(dialog.FileName))
        {
            File.Delete(dialog.FileName);
        }
        File.Move(tempZip, dialog.FileName);

        return new BackupResult
        {
            Cancelled = false,
            ArchivePath = dialog.FileName,
            FileCount = count,
        };
    }

    public static BackupResult Import(NucleusCore core)
    {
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

        string root = Path.GetFullPath(InstallPaths.Root);
        string rootWithSep = root.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        string userSavesRoot = Path.GetFullPath(Path.Combine(Globals.UserEnvironmentRoot, "NucleusCoop"));
        string userSavesWithSep = userSavesRoot.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        string docsSavesRoot = Path.GetFullPath(Path.Combine(Globals.UserDocumentsRoot, "NucleusCoop"));
        string docsSavesWithSep = docsSavesRoot.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        int count = 0;

        using (ZipArchive archive = ZipFile.OpenRead(dialog.FileName))
        {
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                {
                    continue;
                }

                string normalizedEntry = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                string target;
                string allowedPrefix;
                if (normalizedEntry.StartsWith("user-saves" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    string subPath = normalizedEntry.Substring("user-saves".Length + 1);
                    target = Path.GetFullPath(Path.Combine(userSavesRoot, subPath));
                    allowedPrefix = userSavesWithSep;
                }
                else if (normalizedEntry.StartsWith("documents-saves" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    string subPath = normalizedEntry.Substring("documents-saves".Length + 1);
                    target = Path.GetFullPath(Path.Combine(docsSavesRoot, subPath));
                    allowedPrefix = docsSavesWithSep;
                }
                else
                {
                    target = Path.GetFullPath(Path.Combine(root, normalizedEntry));
                    allowedPrefix = rootWithSep;
                }

                if (!target.StartsWith(allowedPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string? dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                entry.ExtractToFile(target, overwrite: true);
                count++;
            }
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
            ArchivePath = dialog.FileName,
            FileCount = count,
            MissingGameExecutables = missing.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        };
    }

    private static int AddDirectoryToZip(ZipArchive archive, string folderPath, string basePath, string entryPrefix)
    {
        if (!Directory.Exists(folderPath))
        {
            return 0;
        }

        int added = 0;
        string normalizedBase = basePath.TrimEnd('\\', '/');
        bool prefixReplacesBase = string.Equals(folderPath.TrimEnd('\\', '/'), normalizedBase, StringComparison.OrdinalIgnoreCase);

        foreach (string file in Directory.GetFiles(folderPath, "*", SearchOption.AllDirectories))
        {
            string rel = file.Substring(normalizedBase.Length + 1).Replace('\\', '/');
            string entryName = prefixReplacesBase ? $"{entryPrefix}/{rel}" : rel;
            archive.CreateEntryFromFile(file, entryName, CompressionLevel.Optimal);
            added++;
        }

        return added;
    }
}
