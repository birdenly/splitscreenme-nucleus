using System.Collections.Generic;
using System.Threading.Tasks;

namespace Nucleus.Bridge.Contracts
{
    /// <summary>
    /// Dedicated save manager for all library games: inspect per-player and main PC save folders,
    /// open in Explorer, delete safely, and transfer/copy saves between players.
    /// </summary>
    [BridgeService("saves")]
    public interface ISavesService
    {
        /// <summary>Returns all library games with their detected save folders and known player profiles.</summary>
        SavesSnapshot List();

        /// <summary>Opens a save folder in Windows File Explorer.</summary>
        void OpenFolder(SavePathRequest request);

        /// <summary>Deletes a save folder (to the Recycle Bin when available) and returns the refreshed snapshot.</summary>
        Task<SavesSnapshot> DeleteFolderAsync(SavePathRequest request);

        /// <summary>Copies a save folder to another player profile (or the main PC profile), backing up any existing destination save first.</summary>
        SavesSnapshot TransferSave(TransferSaveRequest request);
    }

    /// <summary>Full saves overview for the Saves screen.</summary>
    public sealed class SavesSnapshot
    {
        /// <summary>Configured root directory where Nucleus stores per-player save folders.</summary>
        public string SavesRoot { get; set; } = "";

        /// <summary>Known Nucleus player nicknames available as transfer destinations.</summary>
        public List<string> KnownPlayers { get; set; } = new List<string>();

        /// <summary>Library games that declare save paths or have existing save folders.</summary>
        public List<GameSavesInfo> Games { get; set; } = new List<GameSavesInfo>();
    }

    /// <summary>Save metadata and existing save slots for a single library game.</summary>
    public sealed class GameSavesInfo
    {
        /// <summary>Library game GUID.</summary>
        public string GameId { get; set; } = "";

        /// <summary>Display name of the game.</summary>
        public string GameName { get; set; } = "";

        /// <summary>Numeric Steam AppID declared by the handler, if any.</summary>
        public string? SteamAppId { get; set; }

        /// <summary>Relative save path under the user profile folder, if declared by the handler.</summary>
        public string? UserSavePath { get; set; }

        /// <summary>Relative save path under the Documents folder, if declared by the handler.</summary>
        public string? DocumentsSavePath { get; set; }

        /// <summary>Existing save folders found for Nucleus players and the main Windows profile.</summary>
        public List<SaveSlotInfo> Slots { get; set; } = new List<SaveSlotInfo>();
    }

    /// <summary>One existing save folder belonging to a player or the main Windows profile.</summary>
    public sealed class SaveSlotInfo
    {
        /// <summary>Unique identifier of this slot (normalized folder path).</summary>
        public string Id { get; set; } = "";

        /// <summary>Player nickname, or empty when <see cref="IsSystemProfile"/> is true.</summary>
        public string PlayerName { get; set; } = "";

        /// <summary>True when this folder is in the main Windows user profile rather than NucleusCoop.</summary>
        public bool IsSystemProfile { get; set; }

        /// <summary>Save location kind: "userProfile", "documents", "goldberg", or "gse".</summary>
        public string Kind { get; set; } = "userProfile";

        /// <summary>Full path to the save folder on disk.</summary>
        public string Path { get; set; } = "";

        /// <summary>Number of files inside this save folder.</summary>
        public int FileCount { get; set; }

        /// <summary>Total size in bytes of all files inside this save folder.</summary>
        public long SizeBytes { get; set; }

        /// <summary>ISO-8601 UTC timestamp of the newest file in this folder, if any.</summary>
        public string? LastModifiedUtc { get; set; }

        /// <summary>True when deleting this folder sends it to the Windows Recycle Bin.</summary>
        public bool RecycleBin { get; set; }
    }

    /// <summary>Parameters for operations targeting a single save folder path.</summary>
    public sealed class SavePathRequest
    {
        /// <summary>Full path to the save folder.</summary>
        public string Path { get; set; } = "";
    }

    /// <summary>Parameters for <c>saves.transferSave</c>.</summary>
    public sealed class TransferSaveRequest
    {
        /// <summary>Library game GUID.</summary>
        public string GameId { get; set; } = "";

        /// <summary>Full path of the source save folder to copy from.</summary>
        public string SourcePath { get; set; } = "";

        /// <summary>Save location kind ("userProfile", "documents", "goldberg", or "gse").</summary>
        public string Kind { get; set; } = "userProfile";

        /// <summary>Destination player nickname, or "__system__" for the main Windows profile.</summary>
        public string TargetPlayer { get; set; } = "";

        /// <summary>When true and the destination already exists, creates a backup before overwriting.</summary>
        public bool BackupDestination { get; set; } = true;
    }
}
