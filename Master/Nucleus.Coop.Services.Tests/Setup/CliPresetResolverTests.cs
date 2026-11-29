using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services.Profiles;
using Nucleus.Coop.Services.Setup;
using Xunit;

namespace Nucleus.Coop.Services.Tests;

public sealed class CliPresetResolverTests
{
    [Theory]
    [InlineData("auto", 1, ScreenLayout.FullScreen, 1)]
    [InlineData("auto", 2, ScreenLayout.DualHorizontal, 2)]
    [InlineData("auto", 3, ScreenLayout.FourPlayers, 3)]
    [InlineData("auto", 4, ScreenLayout.FourPlayers, 4)]
    [InlineData("auto", 6, ScreenLayout.SixPlayers, 6)]
    [InlineData("DualHorizontal", 4, ScreenLayout.DualHorizontal, 2)]
    [InlineData("DualVertical", 4, ScreenLayout.DualVertical, 2)]
    [InlineData("FourPlayers", 2, ScreenLayout.FourPlayers, 4)]
    [InlineData("FullScreen", 4, ScreenLayout.FullScreen, 1)]
    [InlineData("Custom", 3, ScreenLayout.Custom, 3)]
    public void Resolve_PresetProducesExpectedLayoutAndPlayers(
        string preset,
        int availableDevices,
        ScreenLayout expectedLayout,
        int expectedPlayers)
    {
        CliPresetResolver.ResolvedPreset result = CliPresetResolver.Resolve(preset, null, 0, availableDevices);

        Assert.Equal(expectedLayout, result.Layout);
        Assert.Equal(expectedPlayers, result.TargetPlayers);
    }

    [Fact]
    public void Resolve_ExplicitOverridesTakePrecedence()
    {
        CliPresetResolver.ResolvedPreset result = CliPresetResolver.Resolve("FourPlayers", "DualVertical", 2, 4);

        Assert.Equal(ScreenLayout.DualVertical, result.Layout);
        Assert.Equal(2, result.TargetPlayers);
    }

    [Fact]
    public void ParseLayout_RejectsManualAndCustomAliases()
    {
        Assert.Null(CliPresetResolver.ParseLayout("Manual"));
        Assert.Null(CliPresetResolver.ParseLayout("2p-horizontal"));
        Assert.Equal(ScreenLayout.Custom, CliPresetResolver.ParseLayout("custom"));
    }

    [Fact]
    public void BuildArguments_FormatsProfileAndPresetCorrectly()
    {
        Assert.Equal("--game \"abc-123\"", ProfileShortcut.BuildArguments("abc-123"));
        Assert.Equal("--game \"abc-123\" --profile 2", ProfileShortcut.BuildArguments("abc-123", profileId: 2));
        Assert.Equal("--game \"abc-123\" --preset \"DualHorizontal\"", ProfileShortcut.BuildArguments("abc-123", preset: "DualHorizontal"));
    }
}
