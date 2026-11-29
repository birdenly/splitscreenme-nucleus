using System;
using System.IO;
using Nucleus.Bridge;
using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services.Settings;
using Nucleus.Gaming.Tools.NucleusUsers;
using Xunit;

namespace Nucleus.Coop.Services.Tests.Settings;

public sealed class SavesFolderMigrationTests : IDisposable
{
    private readonly string tempRoot = Path.Combine(Path.GetTempPath(), "nucleus-saves-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public void CopyAndVerify_CopiesNestedSavesWith100PercentMatchAndKeepsSourceIntact()
    {
        string source = Path.Combine(tempRoot, "src");
        string target = Path.Combine(tempRoot, "dst");
        Directory.CreateDirectory(Path.Combine(source, "Player1", "AppData", "Roaming", "GameA"));
        Directory.CreateDirectory(Path.Combine(source, "Player2", "Documents", "GameB"));

        string file1 = Path.Combine(source, "Player1", "AppData", "Roaming", "GameA", "save.dat");
        string file2 = Path.Combine(source, "Player2", "Documents", "GameB", "profile.json");
        File.WriteAllBytes(file1, new byte[] { 1, 2, 3, 4, 5, 42, 99, 255 });
        File.WriteAllText(file2, "{\"level\":12,\"name\":\"Player2\"}");

        SavesMigrationResult result = SavesFolderMigration.CopyAndVerify(source, target);

        Assert.True(result.Verified);
        Assert.Equal(2, result.FileCount);
        Assert.Equal(2, result.VerifiedCount);
        Assert.True(result.CanDeleteOld);
        Assert.True(File.Exists(file1));
        Assert.True(File.Exists(file2));
        Assert.Equal(File.ReadAllBytes(file1), File.ReadAllBytes(Path.Combine(target, "Player1", "AppData", "Roaming", "GameA", "save.dat")));
        Assert.Equal(File.ReadAllText(file2), File.ReadAllText(Path.Combine(target, "Player2", "Documents", "GameB", "profile.json")));
    }

    [Fact]
    public void CopyAndVerify_RejectsTargetInsideSource()
    {
        string source = Path.Combine(tempRoot, "src");
        Directory.CreateDirectory(source);
        string nested = Path.Combine(source, "sub");

        Assert.Throws<BridgeException>(() => SavesFolderMigration.CopyAndVerify(source, nested));
    }

    [Fact]
    public void SplitHomeDriveAndPath_HandlesAlternateDrive()
    {
        (string drive, string homePath) = NucleusEnvironmentPaths.SplitHomeDriveAndPath(@"D:\nucleussaves\Player1");
        Assert.Equal("D:", drive);
        Assert.Equal(@"\nucleussaves\Player1", homePath);
    }

    [Fact]
    public void CopyAndVerify_ResumesExistingFilesAndSelfHealsCorruptedPartialCopy()
    {
        string source = Path.Combine(tempRoot, "src2");
        string target = Path.Combine(tempRoot, "dst2");
        Directory.CreateDirectory(source);

        string okFile = Path.Combine(source, "ok.bin");
        string badFile = Path.Combine(source, "bad.bin");
        File.WriteAllBytes(okFile, new byte[] { 10, 20, 30, 40 });
        File.WriteAllBytes(badFile, new byte[] { 1, 2, 3, 4 });

        // First full copy
        SavesMigrationResult first = SavesFolderMigration.CopyAndVerify(source, target);
        Assert.True(first.Verified);

        // Corrupt bad.bin in destination with same length + same timestamp to simulate stale/corrupt file
        string dstBad = Path.Combine(target, "bad.bin");
        DateTime origTime = File.GetLastWriteTimeUtc(badFile);
        File.WriteAllBytes(dstBad, new byte[] { 9, 9, 9, 9 });
        File.SetLastWriteTimeUtc(dstBad, origTime);

        // Second run must reuse ok.bin and self-heal bad.bin so final SHA-256 matches 100%
        SavesMigrationResult second = SavesFolderMigration.CopyAndVerify(source, target);
        Assert.True(second.Verified);
        Assert.Equal(2, second.VerifiedCount);
        Assert.Equal(File.ReadAllBytes(badFile), File.ReadAllBytes(dstBad));
    }
}
