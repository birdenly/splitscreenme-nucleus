using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services.Profiles;
using Nucleus.Coop.Services.Setup;
using Xunit;

namespace Nucleus.Coop.Services.Tests;

public sealed class CliPresetResolverTests
{
    [Theory]
    [InlineData("auto", 1, ScreenLayout.FullScreen, 1)]
    [InlineData("default", 2, ScreenLayout.DualHorizontal, 2)]
    [InlineData("auto", 3, ScreenLayout.FourPlayers, 3)]
    [InlineData("auto", 4, ScreenLayout.FourPlayers, 4)]
    [InlineData("auto", 6, ScreenLayout.SixPlayers, 6)]
    [InlineData("2p-horizontal", 4, ScreenLayout.DualHorizontal, 2)]
    [InlineData("2p-vertical", 4, ScreenLayout.DualVertical, 2)]
    [InlineData("3p", 4, ScreenLayout.FourPlayers, 3)]
    [InlineData("4p-grid", 2, ScreenLayout.FourPlayers, 4)]
    [InlineData("fullscreen", 4, ScreenLayout.FullScreen, 1)]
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
        CliPresetResolver.ResolvedPreset result = CliPresetResolver.Resolve("4p-grid", "vertical", 2, 4);

        Assert.Equal(ScreenLayout.DualVertical, result.Layout);
        Assert.Equal(2, result.TargetPlayers);
    }

    [Fact]
    public void BuildArguments_FormatsProfileAndPresetCorrectly()
    {
        Assert.Equal("--game \"abc-123\"", ProfileShortcut.BuildArguments("abc-123"));
        Assert.Equal("--game \"abc-123\" --profile 2", ProfileShortcut.BuildArguments("abc-123", profileId: 2));
        Assert.Equal("--game \"abc-123\" --preset \"2p-horizontal\"", ProfileShortcut.BuildArguments("abc-123", preset: "2p-horizontal"));
    }
}
