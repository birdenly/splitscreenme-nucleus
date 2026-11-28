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
                string folderPath = Path.Combine(root, folderName);
                if (!Directory.Exists(folderPath))
                {
                    continue;
                }

                foreach (string file in Directory.GetFiles(folderPath, "*", SearchOption.AllDirectories))
                {
                    string rel = file.Substring(root.TrimEnd('\\', '/').Length + 1).Replace('\\', '/');
                    archive.CreateEntryFromFile(file, rel, CompressionLevel.Optimal);
                    count++;
                }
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
        int count = 0;

        using (ZipArchive archive = ZipFile.OpenRead(dialog.FileName))
        {
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                {
                    continue;
                }

                string target = Path.GetFullPath(Path.Combine(root, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
                if (!target.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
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
}
