using System.Collections.Generic;

namespace Nucleus.Bridge.Contracts
{
    /// <summary>
    /// Global Steam Bridge configuration, eligible library games with local Steam ownership detection,
    /// and achievement viewing/syncing.
    /// </summary>
    [BridgeService("steamBridge")]
    public interface ISteamBridgeService
    {
        /// <summary>Returns the current global Steam Bridge state, live Steam status, and eligible games from the library.</summary>
        SteamBridgeState Get();

        /// <summary>Enables or disables Steam Bridge globally. Refuses when enabling while Steam is not running.</summary>
        SteamBridgeState SetEnabled(SetEnabledRequest request);

        /// <summary>Returns cached and locally earned achievements for an eligible game.</summary>
        SteamBridgeAchievementsResult GetAchievements(GameRequest request);

        /// <summary>Briefly connects to Steam to fetch the latest achievement names and unlock status for an eligible game.</summary>
        SteamBridgeAchievementsResult SyncAchievements(GameRequest request);
    }

    /// <summary>Global Steam Bridge status and list of eligible library games.</summary>
    public sealed class SteamBridgeState
    {
        /// <summary>Whether Steam Bridge is enabled globally in settings.</summary>
        public bool Enabled { get; set; }

        /// <summary>Whether the Steam client is currently running on this PC.</summary>
        public bool SteamRunning { get; set; }

        /// <summary>Library games whose handler defines a valid numeric Steam AppID.</summary>
        public List<SteamBridgeGame> Games { get; set; } = new List<SteamBridgeGame>();
    }

    /// <summary>A library game eligible to run with Steam Bridge.</summary>
    public sealed class SteamBridgeGame
    {
        /// <summary>Library game GUID.</summary>
        public string GameId { get; set; } = "";

        /// <summary>Display name of the game.</summary>
        public string GameName { get; set; } = "";

        /// <summary>Numeric Steam AppID declared by the handler.</summary>
        public string SteamAppId { get; set; } = "";

        /// <summary>True when the AppID was found in a local Steam library (libraryfolders.vdf / appmanifest).</summary>
        public bool OwnedInSteam { get; set; }

        /// <summary>Total known achievements from cached schema or local saves.</summary>
        public int AchievementCount { get; set; }

        /// <summary>Number of unlocked achievements.</summary>
        public int UnlockedCount { get; set; }
    }

    /// <summary>Achievements list for a single eligible game.</summary>
    public sealed class SteamBridgeAchievementsResult
    {
        /// <summary>Library game GUID.</summary>
        public string GameId { get; set; } = "";

        /// <summary>Display name of the game.</summary>
        public string GameName { get; set; } = "";

        /// <summary>Numeric Steam AppID.</summary>
        public string SteamAppId { get; set; } = "";

        /// <summary>True when the AppID was found in a local Steam library.</summary>
        public bool OwnedInSteam { get; set; }

        /// <summary>True when an achievement schema has been fetched from Steam.</summary>
        public bool HasSchema { get; set; }

        /// <summary>Achievements with display name and unlocked/locked state.</summary>
        public List<SteamBridgeAchievement> Achievements { get; set; } = new List<SteamBridgeAchievement>();
    }

    /// <summary>A single Steam achievement entry.</summary>
    public sealed class SteamBridgeAchievement
    {
        /// <summary>Steam API identifier of the achievement.</summary>
        public string Id { get; set; } = "";

        /// <summary>Display name of the achievement.</summary>
        public string Name { get; set; } = "";

        /// <summary>True when unlocked on Steam or locally in Goldberg/SteamBridge saves.</summary>
        public bool Unlocked { get; set; }
    }
}
