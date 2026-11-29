using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Nucleus.Bridge;
using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services.Startup;
using Nucleus.Gaming;
using Nucleus.Gaming.App.Settings;
using Nucleus.Gaming.Coop;

namespace Nucleus.Coop.Services.Settings;

/// <summary>
/// Safely migrates the NucleusCoop saves/environment folder to another directory or drive with
/// pre-flight validation, full SHA-256 verification, atomic settings switch, and explicit old-folder cleanup.
/// </summary>
public static class SavesFolderMigration
{
    private const long FreeSpaceMarginBytes = 32L * 1024 * 1024;
    private static string? lastMigratedOldPath;

    public static SavesFolderInfo GetInfo() => new SavesFolderInfo
    {
        CurrentPath = Globals.NucleusSavesRoot,
        DefaultPath = Globals.DefaultSavesRoot,
        IsCustom = Globals.HasCustomSavesFolder,
    };

    public static Task<SavesMigrationResult> MoveAsync(
        NucleusCore core,
        string targetPath,
        CancellationToken cancellationToken)
    {
        IGameHandler? activeHandler = GameProfile.I_GameHandler;
        if (activeHandler != null && !activeHandler.HasEnded)
        {
            throw new BridgeException(BridgeErrorKind.Conflict, "Cannot move the saves folder while a game session is running.");
        }

        string sourceRoot = Path.GetFullPath(Globals.NucleusSavesRoot).TrimEnd('\\', '/');
        bool resetToDefault = string.IsNullOrWhiteSpace(targetPath);
        string resolvedTarget = Path.GetFullPath(resetToDefault ? Globals.DefaultSavesRoot : targetPath.Trim()).TrimEnd('\\', '/');

        ValidatePaths(sourceRoot, resolvedTarget);

        return Task.Run(() =>
        {
            SavesMigrationResult result = CopyAndVerify(
                sourceRoot,
                resolvedTarget,
                progress => core.Events.Emit(progress),
                cancellationToken);

            // Switch Settings.ini ONLY after 100% verification succeeded.
            App_Misc.CustomSavesFolder = resetToDefault ? string.Empty : resolvedTarget;
            lastMigratedOldPath = result.CanDeleteOld ? sourceRoot : null;
            core.Notifier.Everything();
            return result;
        }, cancellationToken);
    }

    public static DeleteOldSavesResult DeleteOldFolder(string oldPath)
    {
        if (string.IsNullOrWhiteSpace(oldPath))
        {
            throw new BridgeException(BridgeErrorKind.InvalidParams, "Old saves folder path is required.");
        }

        string normalized = Path.GetFullPath(oldPath.Trim()).TrimEnd('\\', '/');
        string currentActive = Path.GetFullPath(Globals.NucleusSavesRoot).TrimEnd('\\', '/');

        if (string.Equals(normalized, currentActive, StringComparison.OrdinalIgnoreCase))
        {
            throw new BridgeException(BridgeErrorKind.Conflict, "Cannot delete the currently active saves folder.");
        }

        if (string.IsNullOrEmpty(lastMigratedOldPath) ||
            !string.Equals(normalized, lastMigratedOldPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new BridgeException(BridgeErrorKind.Conflict, "Only the previously migrated saves folder can be deleted here.");
        }

        if (!Directory.Exists(normalized))
        {
            lastMigratedOldPath = null;
            return new DeleteOldSavesResult { Deleted = true, SkippedFiles = 0 };
        }

        int skipped = DeleteDirectoryBestEffort(normalized);
        bool fullyDeleted = !Directory.Exists(normalized);
        if (fullyDeleted)
        {
            lastMigratedOldPath = null;
        }

        return new DeleteOldSavesResult
        {
            Deleted = fullyDeleted,
            SkippedFiles = skipped,
        };
    }

    /// <summary>
    /// Core copy + 100% SHA-256 verification engine. Throws on any copy or integrity failure without modifying
    /// <paramref name="sourceRoot"/> or <c>Settings.ini</c>. Exposed for direct automated testing.
    /// </summary>
    public static SavesMigrationResult CopyAndVerify(
        string sourceRoot,
        string targetRoot,
        Action<SavesMoveProgress>? reportProgress = null,
        CancellationToken cancellationToken = default)
    {
        sourceRoot = Path.GetFullPath(sourceRoot).TrimEnd('\\', '/');
        targetRoot = Path.GetFullPath(targetRoot).TrimEnd('\\', '/');
        ValidatePaths(sourceRoot, targetRoot);

        reportProgress?.Invoke(new SavesMoveProgress { Phase = "scanning", Done = 0, Total = 0 });

        Directory.CreateDirectory(targetRoot);
        VerifyWritableDirectory(targetRoot);

        List<(string SourceFile, string RelativePath, long Length, DateTime LastWriteUtc)> files = new List<(string, string, long, DateTime)>();
        long totalBytes = 0;

        if (Directory.Exists(sourceRoot))
        {
            CollectFiles(sourceRoot, sourceRoot, files, ref totalBytes, cancellationToken);
        }

        long bytesToCopy = 0;
        foreach ((string _, string relPath, long len, DateTime _) in files)
        {
            string destFile = Path.Combine(targetRoot, relPath);
            if (!File.Exists(destFile))
            {
                bytesToCopy += len;
            }
            else
            {
                long existing = new FileInfo(destFile).Length;
                if (len > existing)
                {
                    bytesToCopy += len - existing;
                }
            }
        }

        VerifyDiskSpace(targetRoot, bytesToCopy);

        int total = files.Count;
        int done = 0;
        Stopwatch clock = Stopwatch.StartNew();
        long lastEmitMs = -100;

        reportProgress?.Invoke(new SavesMoveProgress { Phase = "copying", Done = 0, Total = total });

        foreach ((string sourceFile, string relPath, long expectedLength, DateTime expectedWriteUtc) in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string destFile = Path.Combine(targetRoot, relPath);
            string? destDir = Path.GetDirectoryName(destFile);
            if (!string.IsNullOrEmpty(destDir) && !Directory.Exists(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            // Resume/reuse: skip re-copying files already present with matching size and timestamp
            // (every file is still verified by SHA-256 in the next phase).
            bool alreadyMatchesMeta = false;
            if (File.Exists(destFile))
            {
                FileInfo dstInfo = new FileInfo(destFile);
                alreadyMatchesMeta = dstInfo.Length == expectedLength && dstInfo.LastWriteTimeUtc == expectedWriteUtc;
            }

            if (!alreadyMatchesMeta)
            {
                CopyFileWithSharedRead(sourceFile, destFile, expectedWriteUtc);
            }

            done++;
            if (done == total || clock.ElapsedMilliseconds - lastEmitMs >= 100)
            {
                lastEmitMs = clock.ElapsedMilliseconds;
                reportProgress?.Invoke(new SavesMoveProgress { Phase = "copying", Done = done, Total = total });
            }
        }

        // Verification pass: 100% file existence, byte length, and SHA-256 equality check.
        int verified = 0;
        lastEmitMs = -100;
        reportProgress?.Invoke(new SavesMoveProgress { Phase = "verifying", Done = 0, Total = total });

        foreach ((string sourceFile, string relPath, long expectedLength, DateTime expectedWriteUtc) in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string destFile = Path.Combine(targetRoot, relPath);
            if (!File.Exists(destFile))
            {
                throw new IOException($"Verification failed: missing copied file '{relPath}'.");
            }

            bool matched = new FileInfo(destFile).Length == expectedLength &&
                           string.Equals(ComputeSha256(sourceFile), ComputeSha256(destFile), StringComparison.Ordinal);

            if (!matched)
            {
                // Self-healing fallback: re-copy once if a reused/partial file differed, then re-verify.
                CopyFileWithSharedRead(sourceFile, destFile, expectedWriteUtc);
                long actualLength = new FileInfo(destFile).Length;
                if (actualLength != expectedLength)
                {
                    throw new IOException($"Verification failed: size mismatch for '{relPath}' (expected {expectedLength}, got {actualLength}).");
                }

                if (!string.Equals(ComputeSha256(sourceFile), ComputeSha256(destFile), StringComparison.Ordinal))
                {
                    throw new IOException($"Verification failed: SHA-256 mismatch for '{relPath}'.");
                }
            }

            verified++;
            if (verified == total || clock.ElapsedMilliseconds - lastEmitMs >= 100)
            {
                lastEmitMs = clock.ElapsedMilliseconds;
                reportProgress?.Invoke(new SavesMoveProgress { Phase = "verifying", Done = verified, Total = total });
            }
        }

        if (verified != total)
        {
            throw new IOException($"Verification incomplete: verified {verified} of {total} files.");
        }

        return new SavesMigrationResult
        {
            OldPath = sourceRoot,
            NewPath = targetRoot,
            FileCount = total,
            VerifiedCount = verified,
            TotalBytes = totalBytes,
            Verified = true,
            CanDeleteOld = Directory.Exists(sourceRoot) && total > 0,
        };
    }

    private static void ValidatePaths(string sourceRoot, string targetRoot)
    {
        if (string.Equals(sourceRoot, targetRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new BridgeException(BridgeErrorKind.InvalidParams, "The selected folder is already the active saves folder.");
        }

        string sourceWithSep = sourceRoot + Path.DirectorySeparatorChar;
        string targetWithSep = targetRoot + Path.DirectorySeparatorChar;

        if (targetRoot.StartsWith(sourceWithSep, StringComparison.OrdinalIgnoreCase))
        {
            throw new BridgeException(BridgeErrorKind.InvalidParams, "The new saves folder cannot be inside the current saves folder.");
        }

        if (sourceRoot.StartsWith(targetWithSep, StringComparison.OrdinalIgnoreCase))
        {
            throw new BridgeException(BridgeErrorKind.InvalidParams, "The new saves folder cannot be a parent of the current saves folder.");
        }

        string? root = Path.GetPathRoot(targetRoot);
        if (string.IsNullOrEmpty(root) || string.Equals(targetRoot.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            throw new BridgeException(BridgeErrorKind.InvalidParams, "Please select a subfolder (for example D:\\NucleusSaves) instead of a drive root.");
        }
    }

    private static void VerifyWritableDirectory(string dir)
    {
        string probe = Path.Combine(dir, $".nucleus-write-test-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
        }
        catch (Exception ex)
        {
            throw new BridgeException(BridgeErrorKind.Unavailable, $"The selected folder is not writable: {ex.Message}");
        }
    }

    private static void VerifyDiskSpace(string targetRoot, long requiredBytes)
    {
        try
        {
            string? root = Path.GetPathRoot(targetRoot);
            if (!string.IsNullOrEmpty(root))
            {
                DriveInfo drive = new DriveInfo(root);
                if (drive.IsReady && drive.AvailableFreeSpace < requiredBytes + FreeSpaceMarginBytes)
                {
                    throw new BridgeException(
                        BridgeErrorKind.Unavailable,
                        $"Not enough free space on drive {drive.Name}. Need at least {(requiredBytes + FreeSpaceMarginBytes) / (1024 * 1024)} MB.");
                }
            }
        }
        catch (BridgeException)
        {
            throw;
        }
        catch
        {
            // Ignore DriveInfo errors for UNC/virtual paths; write test already passed.
        }
    }

    private static void CollectFiles(
        string currentDir,
        string sourceRoot,
        List<(string SourceFile, string RelativePath, long Length, DateTime LastWriteUtc)> files,
        ref long totalBytes,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        foreach (string file in Directory.EnumerateFiles(currentDir))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string rel = file.Substring(sourceRoot.Length).TrimStart('\\', '/');
            FileInfo fi = new FileInfo(file);
            files.Add((file, rel, fi.Length, fi.LastWriteTimeUtc));
            totalBytes += fi.Length;
        }

        foreach (string subDir in Directory.EnumerateDirectories(currentDir))
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileAttributes attrs = File.GetAttributes(subDir);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
            {
                continue; // Do not follow symlinks/junctions to prevent infinite loops or unintended copies.
            }

            CollectFiles(subDir, sourceRoot, files, ref totalBytes, cancellationToken);
        }
    }

    private static void CopyFileWithSharedRead(string sourceFile, string destFile, DateTime lastWriteUtc)
    {
        using (FileStream src = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (FileStream dst = new FileStream(destFile, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            src.CopyTo(dst);
        }

        try
        {
            File.SetLastWriteTimeUtc(destFile, lastWriteUtc);
        }
        catch
        {
            // Timestamp preservation is an optimization for resume; SHA-256 verification still guarantees correctness.
        }
    }

    private static string ComputeSha256(string path)
    {
        using SHA256 sha = SHA256.Create();
        using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        byte[] hash = sha.ComputeHash(stream);
        return BitConverter.ToString(hash).Replace("-", string.Empty);
    }

    private static int DeleteDirectoryBestEffort(string dir)
    {
        int skipped = 0;
        foreach (string file in Directory.EnumerateFiles(dir))
        {
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
            }
            catch
            {
                skipped++;
            }
        }

        foreach (string sub in Directory.EnumerateDirectories(dir))
        {
            FileAttributes attrs = File.GetAttributes(sub);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
            {
                try { Directory.Delete(sub, false); } catch { skipped++; }
                continue;
            }

            skipped += DeleteDirectoryBestEffort(sub);
        }

        try
        {
            if (!Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir, false);
            }
        }
        catch
        {
            skipped++;
        }

        return skipped;
    }
}
