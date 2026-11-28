using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services.Library;
using Xunit;

namespace Nucleus.Coop.Services.Tests.Library;

public sealed class StoreScannersTests
{
    [Fact]
    public void ParseGogRegistryEntry_ReadsIdNameAndFolder()
    {
        InstalledGame? game = InstalledGamesScanner.ParseGogRegistryEntry(
            "1207658924",
            "1207658924",
            "Terraria",
            @"D:/Games/GOG/Terraria/");

        Assert.NotNull(game);
        Assert.Equal(GameStore.Gog, game!.Store);
        Assert.Equal("1207658924", game.StoreId);
        Assert.Equal("Terraria", game.Name);
        Assert.Equal(@"D:\Games\GOG\Terraria", game.InstallFolder);
    }

    [Fact]
    public void ParseUbisoftEntry_FallsBackToFolderNameWhenDisplayNameMissing()
    {
        InstalledGame? game = InstalledGamesScanner.ParseUbisoftEntry(
            "1803",
            null,
            @"C:/Program Files (x86)/Ubisoft/Ubisoft Game Launcher/games/Far Cry 5/");

        Assert.NotNull(game);
        Assert.Equal(GameStore.Ubisoft, game!.Store);
        Assert.Equal("1803", game.StoreId);
        Assert.Equal("Far Cry 5", game.Name);
        Assert.Equal(@"C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher\games\Far Cry 5", game.InstallFolder);
    }

    [Fact]
    public void ParseEaEntry_UsesDisplayNameOrSubKeyName()
    {
        InstalledGame? withDisplay = InstalledGamesScanner.ParseEaEntry(
            "It Takes Two",
            "It Takes Two",
            @"D:\EA Games\It Takes Two\");

        InstalledGame? fallback = InstalledGamesScanner.ParseEaEntry(
            "A Way Out",
            null,
            @"D:\EA Games\A Way Out\");

        Assert.NotNull(withDisplay);
        Assert.Equal(GameStore.Ea, withDisplay!.Store);
        Assert.Equal("It Takes Two", withDisplay.Name);

        Assert.NotNull(fallback);
        Assert.Equal(GameStore.Ea, fallback!.Store);
        Assert.Equal("A Way Out", fallback.Name);
    }

    [Fact]
    public void Parsers_ReturnNullWhenInstallFolderMissing()
    {
        Assert.Null(InstalledGamesScanner.ParseGogRegistryEntry("1", "1", "Game", null));
        Assert.Null(InstalledGamesScanner.ParseUbisoftEntry("1", "Game", ""));
        Assert.Null(InstalledGamesScanner.ParseEaEntry("Game", "Game", "   "));
    }
}
