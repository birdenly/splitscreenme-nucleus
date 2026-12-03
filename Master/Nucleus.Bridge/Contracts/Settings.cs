using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Nucleus.Bridge.Contracts
{
    /// <summary>
    /// App settings, described by a schema so the UI renders them generically: adding a setting only takes C#.
    /// Values travel as strings (as stored in Settings.ini); the field type says how to edit and parse them.
    /// </summary>
    [BridgeService("settings")]
    public interface ISettingsService
    {
        /// <summary>Sections and fields.</summary>
        Task<SettingsSchema> GetSchema();

        /// <summary>Current values, by field key.</summary>
        Dictionary<string, string> GetValues();

        /// <summary>Saves values. Returns the invalid fields; nothing is saved when the list is not empty.</summary>
        List<ValidationError> SetValues(SetSettingsRequest request);

        /// <summary>Global player nicknames and Steam IDs.</summary>
        PlayerIdentities GetPlayers();

        /// <summary>Saves global player nicknames and Steam IDs. Returns the invalid fields; nothing is saved when the list is not empty.</summary>
        List<ValidationError> SetPlayers(PlayerIdentities players);

        /// <summary>Waits for the user to press a gamepad button combination and returns it (for gamepad shortcut fields). Cancel to stop waiting.</summary>
        Task<string> CaptureGamepadCombo(CaptureComboRequest request, CancellationToken cancellationToken);

        /// <summary>
        /// The game folders of the automatic game search (<c>library.searchGames</c>) and whether the search runs after a handler install.
        /// The switch itself is the setting <c>misc.autoSearchGame</c> (section <c>gameFolders</c>).
        /// </summary>
        GameFolders GetGameFolders();

        /// <summary>Adds a game folder. Throws <c>notFound</c> when the folder doesn't exist; a folder already saved is kept once.</summary>
        GameFolders AddGameFolder(GameFolderRequest request);

        /// <summary>Removes a game folder. Unknown folders are ignored.</summary>
        GameFolders RemoveGameFolder(GameFolderRequest request);

        /// <summary>Exports settings, handlers, profiles and custom covers to a backup zip archive.</summary>
        Task<BackupResult> ExportBackup(CancellationToken cancellationToken);

        /// <summary>Imports a backup zip archive and reports any game executables missing on this PC.</summary>
        Task<BackupResult> ImportBackup(CancellationToken cancellationToken);

        /// <summary>Returns the current NucleusCoop saves folder and whether a custom location is configured.</summary>
        SavesFolderInfo GetSavesFolder();

        /// <summary>
        /// Copies all files from the current saves folder to a new folder, verifies 100% SHA-256 integrity,
        /// and switches Settings.ini only after verification passes. Never deletes the old folder automatically.
        /// </summary>
        Task<SavesMigrationResult> MoveSavesFolder(MoveSavesFolderRequest request, CancellationToken cancellationToken);

        /// <summary>Deletes the previous saves folder after the user confirms the verified migration.</summary>
        DeleteOldSavesResult DeleteOldSavesFolder(GameFolderRequest request);

        /// <summary>Lists all library games and their per-game ProtoInput input translation mappings (<c>mappings\&lt;GUID&gt;.json</c>).</summary>
        InputMappingsResponse ListInputMappings();

        /// <summary>Saves a per-game input translation mapping as shareable JSON in <c>mappings\&lt;GUID&gt;.json</c>.</summary>
        SaveInputMappingResult SaveInputMapping(GameInputMappingDto mapping);

        /// <summary>Deletes a game's custom JSON mapping, reverting to handler defaults.</summary>
        GameInputMappingDto DeleteInputMapping(InputMappingGameRequest request);

        /// <summary>Imports a shareable JSON mapping string and links it to the requested game GUID (or the JSON's own gameGuid).</summary>
        SaveInputMappingResult ImportInputMapping(ImportInputMappingRequest request);

        /// <summary>Exports a game's current mapping as formatted shareable JSON.</summary>
        ExportInputMappingResult ExportInputMapping(InputMappingGameRequest request);
    }

    /// <summary>Current NucleusCoop saves/environment folder state.</summary>
    public sealed class SavesFolderInfo
    {
        public string CurrentPath { get; set; } = "";
        public string DefaultPath { get; set; } = "";
        public bool IsCustom { get; set; }
    }

    /// <summary>Parameters of <see cref="ISettingsService.MoveSavesFolder"/>.</summary>
    public sealed class MoveSavesFolderRequest
    {
        /// <summary>Target folder path, or empty to reset back to the default <c>%USERPROFILE%\NucleusCoop</c>.</summary>
        public string TargetPath { get; set; } = "";
    }

    /// <summary>Progress of <see cref="ISettingsService.MoveSavesFolder"/>.</summary>
    [BridgeEvent("settings.savesMoveProgress")]
    public sealed class SavesMoveProgress
    {
        /// <summary>"scanning", "copying", or "verifying".</summary>
        public string Phase { get; set; } = "";
        public int Done { get; set; }
        public int Total { get; set; }
    }

    /// <summary>Result of <see cref="ISettingsService.MoveSavesFolder"/>.</summary>
    public sealed class SavesMigrationResult
    {
        public string OldPath { get; set; } = "";
        public string NewPath { get; set; } = "";
        public int FileCount { get; set; }
        public int VerifiedCount { get; set; }
        public long TotalBytes { get; set; }
        public bool Verified { get; set; }
        public bool CanDeleteOld { get; set; }
    }

    /// <summary>Result of <see cref="ISettingsService.DeleteOldSavesFolder"/>.</summary>
    public sealed class DeleteOldSavesResult
    {
        public bool Deleted { get; set; }
        public int SkippedFiles { get; set; }
    }

    /// <summary>Progress of <see cref="ISettingsService.ExportBackup"/> or <see cref="ISettingsService.ImportBackup"/>.</summary>
    [BridgeEvent("settings.backupProgress")]
    public sealed class BackupProgress
    {
        /// <summary>"export" or "import".</summary>
        public string Operation { get; set; } = "";

        /// <summary>Files processed so far.</summary>
        public int Done { get; set; }

        /// <summary>Total files to process (0 while scanning).</summary>
        public int Total { get; set; }
    }

    /// <summary>Result of <see cref="ISettingsService.ExportBackup"/> or <see cref="ISettingsService.ImportBackup"/>.</summary>
    public sealed class BackupResult
    {
        /// <summary>True when the user cancelled the file dialog.</summary>
        public bool Cancelled { get; set; }

        /// <summary>Full path to the backup archive.</summary>
        public string ArchivePath { get; set; } = "";

        /// <summary>Number of files archived or restored.</summary>
        public int FileCount { get; set; }

        /// <summary>Game executables referenced by the restored library that were not found on this PC.</summary>
        public List<string> MissingGameExecutables { get; set; } = new List<string>();
    }

    /// <summary>The folders where the user keeps games, searched for the executables of installed handlers (Nucleus 2.5).</summary>
    public sealed class GameFolders
    {
        /// <summary>
        /// Settings.ini <c>[Misc] AutoSearchGame</c>: true, the game folders are searched after a handler install; false, they are not;
        /// null, the user was never asked (the UI asks once, after a handler install).
        /// </summary>
        public bool? AutoSearch { get; set; }

        /// <summary>Saved folders, sorted.</summary>
        public List<GameFolder> Folders { get; set; } = new List<GameFolder>();
    }

    /// <summary>A saved game folder.</summary>
    public sealed class GameFolder
    {
        /// <summary>Full path.</summary>
        public string Path { get; set; } = "";

        /// <summary>False when the folder can't be found right now (an unplugged drive): it is skipped by searches but stays saved.</summary>
        public bool Exists { get; set; }
    }

    /// <summary>Parameters of <see cref="ISettingsService.AddGameFolder"/> and <see cref="ISettingsService.RemoveGameFolder"/>.</summary>
    public sealed class GameFolderRequest
    {
        /// <summary>Full path of the folder (from <c>dialogs.pickFolder</c>).</summary>
        public string Path { get; set; } = "";
    }

    /// <summary>Parameters of <see cref="ISettingsService.CaptureGamepadCombo"/>.</summary>
    public sealed class CaptureComboRequest
    {
        /// <summary>Number of buttons to capture, 1 or 2 (see <see cref="SettingField.ComboButtons"/>).</summary>
        public int Buttons { get; set; } = 2;
    }

    /// <summary>Shows or enables a field only when another field has a given value.</summary>
    public sealed class SettingCondition
    {
        /// <summary>Key of the other field.</summary>
        public string Key { get; set; } = "";

        /// <summary>Values of the other field for which the condition holds.</summary>
        public List<string> Values { get; set; } = new List<string>();
    }

    /// <summary>How a setting is edited.</summary>
    public enum SettingType
    {
        /// <summary>"true" or "false".</summary>
        Toggle,
        /// <summary>A number between <see cref="SettingField.Min"/> and <see cref="SettingField.Max"/>.</summary>
        Number,
        /// <summary>Free text.</summary>
        Text,
        /// <summary>Free text shown masked.</summary>
        Password,
        /// <summary>One of <see cref="SettingField.Choices"/>.</summary>
        Choice,
        /// <summary>A keyboard shortcut, for example "Ctrl+Alt+K".</summary>
        Hotkey,
        /// <summary>A gamepad button combination, captured with <see cref="ISettingsService.CaptureGamepadCombo"/>.</summary>
        GamepadCombo,
        /// <summary>A file path (picked with <c>dialogs.pickFile</c>).</summary>
        FilePath,
        /// <summary>A folder path (picked with <c>dialogs.pickFolder</c>).</summary>
        FolderPath,
    }

    /// <summary>One setting.</summary>
    public sealed class SettingField
    {
        /// <summary>Key, unique across sections, for example <c>misc.useNicknames</c>.</summary>
        public string Key { get; set; } = "";

        /// <summary>Label.</summary>
        public string Label { get; set; } = "";

        /// <summary>Help text.</summary>
        public string? Description { get; set; }

        /// <summary>How it is edited.</summary>
        public SettingType Type { get; set; }

        /// <summary>Allowed values (choice fields).</summary>
        public List<SettingChoice> Choices { get; set; } = new List<SettingChoice>();

        /// <summary>Minimum (number fields).</summary>
        public double? Min { get; set; }

        /// <summary>Maximum (number fields).</summary>
        public double? Max { get; set; }

        /// <summary>Increment (number fields).</summary>
        public double? Step { get; set; }

        /// <summary>Unit shown after the value, for example "ms".</summary>
        public string? Unit { get; set; }

        /// <summary>Default value.</summary>
        public string? Default { get; set; }

        /// <summary>The change applies after restarting Nucleus.</summary>
        public bool RequiresRestart { get; set; }

        /// <summary>Maximum length (text and password fields).</summary>
        public int? MaxLength { get; set; }

        /// <summary>Buttons in the combination (gamepad combo fields): 1 or 2.</summary>
        public int? ComboButtons { get; set; }

        /// <summary>Shown only when this condition holds.</summary>
        public SettingCondition? VisibleWhen { get; set; }

        /// <summary>Editable only when this condition holds.</summary>
        public SettingCondition? EnabledWhen { get; set; }

        /// <summary>Ask the user to confirm before saving one of these values (for example turning off "Keep Nucleus user accounts").</summary>
        public SettingConfirmation? Confirm { get; set; }
    }

    /// <summary>A confirmation the UI asks before saving some values of a setting.</summary>
    public sealed class SettingConfirmation
    {
        /// <summary>Values that need the confirmation.</summary>
        public List<string> Values { get; set; } = new List<string>();

        /// <summary>Title of the confirmation.</summary>
        public string Title { get; set; } = "";

        /// <summary>What will happen, in plain words.</summary>
        public string Message { get; set; } = "";

        /// <summary>Label of the confirming button, a verb, for example "Turn off".</summary>
        public string ConfirmLabel { get; set; } = "";
    }

    /// <summary>A group of settings.</summary>
    public sealed class SettingsSection
    {
        /// <summary>Id, for example <c>general</c>, <c>hotkeys</c>, <c>audio</c>, <c>layout</c>.</summary>
        public string Id { get; set; } = "";

        /// <summary>Title.</summary>
        public string Title { get; set; } = "";

        /// <summary>Short explanation.</summary>
        public string? Description { get; set; }

        /// <summary>Fields, in order.</summary>
        public List<SettingField> Fields { get; set; } = new List<SettingField>();
    }

    /// <summary>All settings.</summary>
    public sealed class SettingsSchema
    {
        /// <summary>Sections, in order.</summary>
        public List<SettingsSection> Sections { get; set; } = new List<SettingsSection>();

        /// <summary>Gamepad buttons: value as stored in a combo (for example "1024") and label (for example "Guide"). Combos are stored as values joined by "+".</summary>
        public List<SettingChoice> GamepadButtons { get; set; } = new List<SettingChoice>();
    }

    /// <summary>Parameters of <see cref="ISettingsService.SetValues"/>.</summary>
    public sealed class SetSettingsRequest
    {
        /// <summary>Values to save, by field key. Keys not listed keep their value.</summary>
        public Dictionary<string, string> Values { get; set; } = new Dictionary<string, string>();
    }

    /// <summary>Nickname and Steam ID of one player slot.</summary>
    public sealed class PlayerIdentity
    {
        /// <summary>Player number, 1-based.</summary>
        public int Number { get; set; }

        /// <summary>Nickname. Empty means the default.</summary>
        public string Nickname { get; set; } = "";

        /// <summary>Steam ID. Empty means the default.</summary>
        public string SteamId { get; set; } = "";
    }

    /// <summary>Global player nicknames and Steam IDs.</summary>
    public sealed class PlayerIdentities
    {
        /// <summary>Player slots, in order.</summary>
        public List<PlayerIdentity> Players { get; set; } = new List<PlayerIdentity>();

        /// <summary>Nicknames used before, offered as suggestions (read-only).</summary>
        public List<string> NicknameHistory { get; set; } = new List<string>();
    }

    /// <summary>Settings were saved.</summary>
    [BridgeEvent("settings.changed", Invalidates = new[] { "settings.getValues", "settings.getPlayers", "settings.getGameFolders", "settings.listInputMappings" })]
    public sealed class SettingsChanged
    {
        /// <summary>Keys that changed (<c>players</c> for the player slots, <c>gameFolders</c> for the game folders).</summary>
        public List<string> Keys { get; set; } = new List<string>();
    }

    /// <summary>Request targeting a single game's input mapping by GUID.</summary>
    public sealed class InputMappingGameRequest
    {
        /// <summary>Game GUID.</summary>
        public string GameId { get; set; } = "";
    }

    /// <summary>Request to import a shareable JSON input mapping.</summary>
    public sealed class ImportInputMappingRequest
    {
        /// <summary>Target game GUID (optional; falls back to <c>gameGuid</c> inside the JSON).</summary>
        public string? GameId { get; set; }

        /// <summary>Raw JSON text to parse and save.</summary>
        public string Json { get; set; } = "";
    }

    /// <summary>Result of saving or importing a per-game input mapping.</summary>
    public sealed class SaveInputMappingResult
    {
        /// <summary>Saved normalized mapping.</summary>
        public GameInputMappingDto Mapping { get; set; } = new GameInputMappingDto();

        /// <summary>Full path to the saved JSON file inside <c>mappings\</c>.</summary>
        public string FilePath { get; set; } = "";
    }

    /// <summary>Result of exporting a per-game input mapping as shareable JSON.</summary>
    public sealed class ExportInputMappingResult
    {
        /// <summary>Suggested file name (e.g. <c>&lt;GUID&gt;.json</c>).</summary>
        public string FileName { get; set; } = "";

        /// <summary>Formatted JSON contents.</summary>
        public string Json { get; set; } = "";
    }

    /// <summary>Response of <see cref="ISettingsService.ListInputMappings"/>.</summary>
    public sealed class InputMappingsResponse
    {
        /// <summary>Absolute path to the <c>mappings\</c> folder inside the Nucleus install directory.</summary>
        public string MappingsFolder { get; set; } = "";

        /// <summary>Games in the user's library (plus any orphan saved JSON mappings) with their effective mapping.</summary>
        public List<InputMappingGameEntry> Games { get; set; } = new List<InputMappingGameEntry>();
    }

    /// <summary>One game row in the Input Mapping settings tab.</summary>
    public sealed class InputMappingGameEntry
    {
        /// <summary>Game GUID used to link <c>mappings\&lt;GUID&gt;.json</c>.</summary>
        public string GameId { get; set; } = "";

        /// <summary>Display name of the game.</summary>
        public string GameName { get; set; } = "";

        /// <summary>True when a custom JSON file exists in <c>mappings\</c> for this game.</summary>
        public bool HasCustomMapping { get; set; }

        /// <summary>True when the handler itself enables Controller -> K/M translation by default.</summary>
        public bool HandlerControllerToKbm { get; set; }

        /// <summary>True when the handler itself enables K/M -> Controller translation by default.</summary>
        public bool HandlerKbmToController { get; set; }

        /// <summary>True when the handler only supports keyboard/mouse natively (ideal candidate for Controller -> K/M).</summary>
        public bool IsKbmOnly { get; set; }

        /// <summary>True when the handler only supports controllers natively (ideal candidate for K/M -> Controller).</summary>
        public bool IsControllerOnly { get; set; }

        /// <summary>Current mapping values (saved JSON if present, otherwise handler defaults).</summary>
        public GameInputMappingDto Mapping { get; set; } = new GameInputMappingDto();
    }

    /// <summary>Editable ProtoInput translation configuration for one game (serialized as JSON in <c>mappings\&lt;GUID&gt;.json</c>).</summary>
    public sealed class GameInputMappingDto
    {
        /// <summary>Game GUID.</summary>
        public string GameGuid { get; set; } = "";

        /// <summary>Game display name.</summary>
        public string GameName { get; set; } = "";

        /// <summary>"handlerDefault", "controllerToKbm", "kbmToController", or "disabled".</summary>
        public string Mode { get; set; } = "handlerDefault";

        /// <summary>Swap left and right analog sticks (left-handed mode).</summary>
        public bool SwapSticks { get; set; }

        /// <summary>Mouse/aim sensitivity (1-100).</summary>
        public int Sensitivity { get; set; } = 12;

        /// <summary>Mouse/aim acceleration (1-50).</summary>
        public int Acceleration { get; set; } = 4;

        /// <summary>Stick deadzone (0-10, each step = 5% radial deadzone).</summary>
        public int Deadzone { get; set; } = 4;

        /// <summary>Win32 virtual-key code for A button.</summary>
        public int ButtonA { get; set; } = 0x52;

        /// <summary>Win32 virtual-key code for B button.</summary>
        public int ButtonB { get; set; } = 0x43;

        /// <summary>Win32 virtual-key code for X button.</summary>
        public int ButtonX { get; set; } = 0x45;

        /// <summary>Win32 virtual-key code for Y button.</summary>
        public int ButtonY { get; set; } = 0x47;

        /// <summary>Win32 virtual-key code for Right Shoulder (RB).</summary>
        public int ButtonRS { get; set; } = 0x20;

        /// <summary>Win32 virtual-key code for Left Shoulder (LB).</summary>
        public int ButtonLS { get; set; } = 0x11;

        /// <summary>Win32 virtual-key code for D-Pad Right.</summary>
        public int DpadRight { get; set; } = 0x27;

        /// <summary>Win32 virtual-key code for D-Pad Left.</summary>
        public int DpadLeft { get; set; } = 0x25;

        /// <summary>Win32 virtual-key code for D-Pad Up.</summary>
        public int DpadUp { get; set; } = 0x26;

        /// <summary>Win32 virtual-key code for D-Pad Down.</summary>
        public int DpadDown { get; set; } = 0x28;

        /// <summary>Win32 virtual-key code for Right Stick click (RS).</summary>
        public int StickR { get; set; }

        /// <summary>Win32 virtual-key code for Left Stick click (LS).</summary>
        public int StickL { get; set; }

        /// <summary>Win32 virtual-key code for Stick Right (e.g. D).</summary>
        public int StickRight { get; set; } = 0x44;

        /// <summary>Win32 virtual-key code for Stick Left (e.g. A).</summary>
        public int StickLeft { get; set; } = 0x41;

        /// <summary>Win32 virtual-key code for Stick Up (e.g. W).</summary>
        public int StickUp { get; set; } = 0x57;

        /// <summary>Win32 virtual-key code for Stick Down (e.g. S).</summary>
        public int StickDown { get; set; } = 0x53;

        /// <summary>Win32 virtual-key code for Back/View/Option button.</summary>
        public int ButtonOption { get; set; } = 0x1B;

        /// <summary>Win32 virtual-key code for Start/Menu button.</summary>
        public int ButtonStart { get; set; } = 0x0D;

        /// <summary>Enable pixel-scanner overlay mode.</summary>
        public bool Scanner { get; set; }

        /// <summary>Use shoulder buttons to cycle scanner points.</summary>
        public bool ShouldersNextPoint { get; set; }

        /// <summary>A static point flag.</summary>
        public bool AStatic { get; set; }

        /// <summary>A point click flag.</summary>
        public bool APointClick { get; set; }

        /// <summary>A point move flag.</summary>
        public bool APointMove { get; set; }

        /// <summary>B static point flag.</summary>
        public bool BStatic { get; set; }

        /// <summary>B point click flag.</summary>
        public bool BPointClick { get; set; }

        /// <summary>B point move flag.</summary>
        public bool BPointMove { get; set; }

        /// <summary>X static point flag.</summary>
        public bool XStatic { get; set; }

        /// <summary>X point click flag.</summary>
        public bool XPointClick { get; set; }

        /// <summary>X point move flag.</summary>
        public bool XPointMove { get; set; }

        /// <summary>Y static point flag.</summary>
        public bool YStatic { get; set; }

        /// <summary>Y point click flag.</summary>
        public bool YPointClick { get; set; }

        /// <summary>Y point move flag.</summary>
        public bool YPointMove { get; set; }
    }
}
