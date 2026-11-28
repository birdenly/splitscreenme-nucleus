using System;
using Nucleus.Gaming.Tools.HexEdit;
using Xunit;

namespace Nucleus.Coop.Services.Tests;

public sealed class HexPatternTests
{
    [Fact]
    public void ParseAndMatch_SupportsSpaceSeparatedAndWildcards()
    {
        HexPattern pattern = HexPattern.Parse("48 8B ?? ?? 89 45 ??");
        byte[] data = { 0x00, 0x48, 0x8B, 0x12, 0x34, 0x89, 0x45, 0xFF, 0x90 };

        var matches = pattern.FindMatches(data);

        Assert.Single(matches);
        Assert.Equal(1, matches[0]);
    }

    [Fact]
    public void Apply_PreservesWildcardBytesInReplacement()
    {
        HexPattern search = HexPattern.Parse("48 8B ?? ?? 89");
        HexPattern replace = HexPattern.Parse("90 90 ?? ?? EB");
        byte[] data = { 0x48, 0x8B, 0xAA, 0xBB, 0x89 };

        search.Apply(data, 0, replace);

        Assert.Equal(new byte[] { 0x90, 0x90, 0xAA, 0xBB, 0xEB }, data);
    }

    [Theory]
    [InlineData("")]
    [InlineData("48 A? 89")]
    [InlineData("48 ?F 89")]
    [InlineData("488B1")]
    public void Parse_RejectsInvalidPatterns(string bad)
    {
        Assert.ThrowsAny<Exception>(() => HexPattern.Parse(bad));
    }
}
