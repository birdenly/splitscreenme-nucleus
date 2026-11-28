using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services.Library;
using Xunit;

namespace Nucleus.Coop.Services.Tests.Library;

public sealed class FolderExeScanTests : IDisposable
{
    private readonly string root;

    public FolderExeScanTests()
    {
        root = Path.Combine(Path.GetTempPath(), "nucleus-exe-scan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ScanFolder_FindsGameExecutablesAndSkipsNoise()
    {
        string gameDir = Path.Combine(root, "Far Cry 5");
        string redistDir = Path.Combine(gameDir, "_CommonRedist");
        Directory.CreateDirectory(gameDir);
        Directory.CreateDirectory(redistDir);

        string gameExe = Path.Combine(gameDir, "FarCry5.exe");
        File.WriteAllText(gameExe, "");
        File.WriteAllText(Path.Combine(gameDir, "UnityCrashHandler64.exe"), "");
        File.WriteAllText(Path.Combine(gameDir, "unins000.exe"), "");
        File.WriteAllText(Path.Combine(redistDir, "vcredist_x64.exe"), "");

        List<ScannedExecutable> found = ExecutableFinder.ScanFolder(root, CancellationToken.None);

        ScannedExecutable item = Assert.Single(found);
        Assert.Equal("FarCry5.exe", item.ExecutableName);
        Assert.Equal(gameExe, item.ExecutablePath);
        Assert.Equal(gameDir, item.InstallFolder);
    }
}
