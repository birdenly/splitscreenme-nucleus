using Nucleus.Coop.Services.Startup;
using Xunit;

namespace Nucleus.Coop.Services.Tests;

public sealed class EnvironmentCheckerTests
{
    [Theory]
    [InlineData(@"C:\Program Files\NucleusCoop", true)]
    [InlineData(@"C:\Program Files (x86)\NucleusCoop", true)]
    [InlineData(@"C:\Users\alice\OneDrive\Desktop\Nucleus", true)]
    [InlineData(@"C:\Users\alice\Desktop\Nucleus", true)]
    [InlineData(@"C:\NucleusCoop", false)]
    [InlineData(@"D:\Games\Nucleus", false)]
    public void IsBadInstallLocation_DetectsProtectedPaths(string path, bool expectedBad)
    {
        Assert.Equal(expectedBad, EnvironmentChecker.IsBadInstallLocation(path));
    }

    [Theory]
    [InlineData(@"%USERPROFILE%\Documents", false)]
    [InlineData(@"C:\Users\alice\Documents", false)]
    [InlineData(@"C:\Users\alice\OneDrive\Documents", true)]
    [InlineData(@"%USERPROFILE%\OneDrive\Documentos", true)]
    public void IsOneDriveDocumentsPath_DetectsOneDrive(string value, bool expected)
    {
        Assert.Equal(expected, EnvironmentChecker.IsOneDriveDocumentsPath(value));
    }

    [Fact]
    public void IsPathExcluded_MatchesExactOrParentDirectory()
    {
        string[] exclusions = { @"C:\NucleusCoop", @"D:\Tools" };

        Assert.True(EnvironmentChecker.IsPathExcluded(@"C:\NucleusCoop", exclusions));
        Assert.True(EnvironmentChecker.IsPathExcluded(@"D:\Tools\Nucleus", exclusions));
        Assert.False(EnvironmentChecker.IsPathExcluded(@"C:\NucleusCoop2", exclusions));
    }
}
