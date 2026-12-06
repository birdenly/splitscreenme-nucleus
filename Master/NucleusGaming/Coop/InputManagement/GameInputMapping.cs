using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Nucleus.Gaming.Coop.Generic;
using Nucleus.Gaming.Coop.ProtoInput;

namespace Nucleus.Gaming.Coop.InputManagement
{
    /// <summary>
    /// Controls how ProtoInput input translation behaves for a game.
    /// </summary>
    [JsonConverter(typeof(StringEnumConverter))]
    public enum InputTranslationMode
    {
        /// <summary>Keep whatever translation the handler script enables; if a custom JSON mapping exists, its bindings still apply.</summary>
        HandlerDefault = 0,

        /// <summary>Translate XInput Controller -> Keyboard &amp; Mouse (useful for K/M-only games).</summary>
        ControllerToKbm = 1,

        /// <summary>Translate Keyboard &amp; Mouse -> XInput Controller (useful for Controller-only games).</summary>
        KbmToController = 2,

        /// <summary>Disable ProtoInput translation even if the handler enables it.</summary>
        Disabled = 3,
    }

    /// <summary>
    /// Shareable per-game input translation mapping stored as JSON in <c>&lt;NucleusInstallRoot&gt;\mappings\&lt;GUID&gt;.json</c>.
    /// Maps Messenils' ProtoInput <c>TranslateXinputtoMKB</c> and <c>TranslateMKBtoXinput</c> options.
    /// </summary>
    public sealed class GameInputMapping
    {
        public const int CurrentVersion = 1;

        [JsonProperty("version")]
        public int Version { get; set; } = CurrentVersion;

        [JsonProperty("gameGuid")]
        public string GameGuid { get; set; } = "";

        [JsonProperty("gameName")]
        public string GameName { get; set; } = "";

        [JsonProperty("mode")]
        public InputTranslationMode Mode { get; set; } = InputTranslationMode.HandlerDefault;

        [JsonProperty("swapSticks")]
        public bool SwapSticks { get; set; }

        [JsonProperty("sensitivity")]
        public int Sensitivity { get; set; } = 12;

        [JsonProperty("acceleration")]
        public int Acceleration { get; set; } = 4;

        [JsonProperty("deadzone")]
        public int Deadzone { get; set; } = 4;

        // Virtual-Key codes (Win32 VK_*). Defaults match ProtoInputLauncher standard values.
        [JsonProperty("buttonA")]
        public int ButtonA { get; set; } = 0x52; // R

        [JsonProperty("buttonB")]
        public int ButtonB { get; set; } = 0x43; // C

        [JsonProperty("buttonX")]
        public int ButtonX { get; set; } = 0x45; // E

        [JsonProperty("buttonY")]
        public int ButtonY { get; set; } = 0x47; // G

        [JsonProperty("buttonRS")]
        public int ButtonRS { get; set; } = 0x20; // Space (RB)

        [JsonProperty("buttonLS")]
        public int ButtonLS { get; set; } = 0x11; // Ctrl (LB)

        [JsonProperty("dpadRight")]
        public int DpadRight { get; set; } = 0x27; // Right

        [JsonProperty("dpadLeft")]
        public int DpadLeft { get; set; } = 0x25; // Left

        [JsonProperty("dpadUp")]
        public int DpadUp { get; set; } = 0x26; // Up

        [JsonProperty("dpadDown")]
        public int DpadDown { get; set; } = 0x28; // Down

        [JsonProperty("stickR")]
        public int StickR { get; set; } = 0; // RS Click

        [JsonProperty("stickL")]
        public int StickL { get; set; } = 0; // LS Click

        [JsonProperty("stickRight")]
        public int StickRight { get; set; } = 0x44; // D

        [JsonProperty("stickLeft")]
        public int StickLeft { get; set; } = 0x41; // A

        [JsonProperty("stickUp")]
        public int StickUp { get; set; } = 0x57; // W

        [JsonProperty("stickDown")]
        public int StickDown { get; set; } = 0x53; // S

        [JsonProperty("buttonOption")]
        public int ButtonOption { get; set; } = 0x1B; // Escape (Back/View)

        [JsonProperty("buttonStart")]
        public int ButtonStart { get; set; } = 0x0D; // Return (Start/Menu)

        // Advanced pixel-scanner / static-point click options from Messenils' ProtoInput.
        [JsonProperty("scanner")]
        public bool Scanner { get; set; }

        [JsonProperty("shouldersNextPoint")]
        public bool ShouldersNextPoint { get; set; }

        [JsonProperty("aStatic")]
        public bool AStatic { get; set; }

        [JsonProperty("aPointClick")]
        public bool APointClick { get; set; }

        [JsonProperty("aPointMove")]
        public bool APointMove { get; set; }

        [JsonProperty("bStatic")]
        public bool BStatic { get; set; }

        [JsonProperty("bPointClick")]
        public bool BPointClick { get; set; }

        [JsonProperty("bPointMove")]
        public bool BPointMove { get; set; }

        [JsonProperty("xStatic")]
        public bool XStatic { get; set; }

        [JsonProperty("xPointClick")]
        public bool XPointClick { get; set; }

        [JsonProperty("xPointMove")]
        public bool XPointMove { get; set; }

        [JsonProperty("yStatic")]
        public bool YStatic { get; set; }

        [JsonProperty("yPointClick")]
        public bool YPointClick { get; set; }

        [JsonProperty("yPointMove")]
        public bool YPointMove { get; set; }

        /// <summary>Creates a mapping initialized from a handler's <see cref="ProtoInputOptions"/> defaults.</summary>
        public static GameInputMapping FromHandlerDefaults(GenericGameInfo game)
        {
            var m = new GameInputMapping
            {
                GameGuid = game?.GUID ?? "",
                GameName = game?.GameName ?? "",
                Mode = InputTranslationMode.HandlerDefault,
            };

            if (game?.ProtoInput == null)
            {
                return m;
            }

            ProtoInputOptions p = game.ProtoInput;
            m.SwapSticks = p.TranslateXSwapSticks;
            if (p.TranslateXSensitivity > 0) m.Sensitivity = p.TranslateXSensitivity;
            if (p.TranslateXAccelration > 0) m.Acceleration = p.TranslateXAccelration;
            if (p.TranslateXDeadzone > 0) m.Deadzone = p.TranslateXDeadzone;

            if (p.TranslateXButtonA > 0) m.ButtonA = p.TranslateXButtonA;
            if (p.TranslateXButtonB > 0) m.ButtonB = p.TranslateXButtonB;
            if (p.TranslateXButtonX > 0) m.ButtonX = p.TranslateXButtonX;
            if (p.TranslateXButtonY > 0) m.ButtonY = p.TranslateXButtonY;
            if (p.TranslateXButtonRS > 0) m.ButtonRS = p.TranslateXButtonRS;
            if (p.TranslateXButtonLS > 0) m.ButtonLS = p.TranslateXButtonLS;

            if (p.TranslateXButtonRight > 0) m.DpadRight = p.TranslateXButtonRight;
            if (p.TranslateXButtonLeft > 0) m.DpadLeft = p.TranslateXButtonLeft;
            if (p.TranslateXButtonUp > 0) m.DpadUp = p.TranslateXButtonUp;
            if (p.TranslateXButtonDown > 0) m.DpadDown = p.TranslateXButtonDown;

            if (p.TranslateXStickR > 0) m.StickR = p.TranslateXStickR;
            if (p.TranslateXStickL > 0) m.StickL = p.TranslateXStickL;

            if (p.TranslateXStickRight > 0) m.StickRight = p.TranslateXStickRight;
            if (p.TranslateXStickLeft > 0) m.StickLeft = p.TranslateXStickLeft;
            if (p.TranslateXStickUp > 0) m.StickUp = p.TranslateXStickUp;
            if (p.TranslateXStickDown > 0) m.StickDown = p.TranslateXStickDown;

            if (p.TranslateXButtonOption > 0) m.ButtonOption = p.TranslateXButtonOption;
            if (p.TranslateXButtonStart > 0) m.ButtonStart = p.TranslateXButtonStart;

            m.Scanner = p.TranslateXScanner;
            m.ShouldersNextPoint = p.TranslateXShouldersNextPoint;
            m.AStatic = p.TranslateXAstatic;
            m.APointClick = p.TranslateXAPointClick;
            m.APointMove = p.TranslateXAPointMove;
            m.BStatic = p.TranslateXBstatic;
            m.BPointClick = p.TranslateXBPointClick;
            m.BPointMove = p.TranslateXBPointMove;
            m.XStatic = p.TranslateXXstatic;
            m.XPointClick = p.TranslateXXPointClick;
            m.XPointMove = p.TranslateXXPointMove;
            m.YStatic = p.TranslateXYstatic;
            m.YPointClick = p.TranslateXYPointClick;
            m.YPointMove = p.TranslateXYPointMove;

            return m;
        }

        public void Normalize()
        {
            Version = CurrentVersion;
            GameGuid = (GameGuid ?? "").Trim();
            GameName = (GameName ?? "").Trim();
            Sensitivity = Clamp(Sensitivity, 1, 100);
            Acceleration = Clamp(Acceleration, 1, 50);
            Deadzone = Clamp(Deadzone, 0, 10);
            ButtonA = ClampVk(ButtonA);
            ButtonB = ClampVk(ButtonB);
            ButtonX = ClampVk(ButtonX);
            ButtonY = ClampVk(ButtonY);
            ButtonRS = ClampVk(ButtonRS);
            ButtonLS = ClampVk(ButtonLS);
            DpadRight = ClampVk(DpadRight);
            DpadLeft = ClampVk(DpadLeft);
            DpadUp = ClampVk(DpadUp);
            DpadDown = ClampVk(DpadDown);
            StickR = ClampVk(StickR);
            StickL = ClampVk(StickL);
            StickRight = ClampVk(StickRight);
            StickLeft = ClampVk(StickLeft);
            StickUp = ClampVk(StickUp);
            StickDown = ClampVk(StickDown);
            ButtonOption = ClampVk(ButtonOption);
            ButtonStart = ClampVk(ButtonStart);
        }

        private static int Clamp(int value, int min, int max) => value < min ? min : (value > max ? max : value);
        private static int ClampVk(int vk) => vk < 0 || vk > 255 ? 0 : vk;
    }

    /// <summary>
    /// Stores and loads per-game <see cref="GameInputMapping"/> JSON files inside <c>&lt;NucleusInstallRoot&gt;\mappings\</c>,
    /// linked by each game's GUID, and applies them onto <see cref="GenericGameInfo"/> without mutating handler defaults permanently.
    /// </summary>
    public static class InputMappingStore
    {
        private static readonly JsonSerializerSettings SerializerSettings = new JsonSerializerSettings
        {
            Formatting = Formatting.Indented,
            NullValueHandling = NullValueHandling.Ignore,
        };

        // Captures each GenericGameInfo instance's original handler translation defaults before any JSON override is applied.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GenericGameInfo, HandlerTranslationSnapshot> DefaultSnapshots =
            new System.Runtime.CompilerServices.ConditionalWeakTable<GenericGameInfo, HandlerTranslationSnapshot>();

        /// <summary>Override root directory for unit tests. When null, uses <c>&lt;Globals.NucleusInstallRoot&gt;\mappings</c>.</summary>
        public static string CustomMappingsDirectory { get; set; }

        /// <summary>Directory where shareable per-game JSON mapping files are stored.</summary>
        public static string MappingsDirectory =>
            !string.IsNullOrWhiteSpace(CustomMappingsDirectory)
                ? CustomMappingsDirectory
                : Path.Combine(Globals.NucleusInstallRoot, "mappings");

        /// <summary>Returns the canonical JSON path for <paramref name="gameGuid"/>.</summary>
        public static string GetFilePath(string gameGuid)
        {
            string safe = SanitizeGuidFileName(gameGuid);
            return Path.Combine(MappingsDirectory, safe + ".json");
        }

        /// <summary>Loads the saved mapping for <paramref name="gameGuid"/>, or null if none exists.</summary>
        public static GameInputMapping Load(string gameGuid)
        {
            if (string.IsNullOrWhiteSpace(gameGuid))
            {
                return null;
            }

            string directPath = GetFilePath(gameGuid);
            if (File.Exists(directPath))
            {
                return TryReadFile(directPath);
            }

            // Fallback: if a user dropped a shared JSON file with a custom filename, match by its internal gameGuid.
            string dir = MappingsDirectory;
            if (!Directory.Exists(dir))
            {
                return null;
            }

            foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
            {
                GameInputMapping candidate = TryReadFile(file);
                if (candidate != null && string.Equals(candidate.GameGuid, gameGuid, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }

            return null;
        }

        /// <summary>Lists all valid saved mappings found in <see cref="MappingsDirectory"/>.</summary>
        public static List<GameInputMapping> ListAll()
        {
            var results = new List<GameInputMapping>();
            string dir = MappingsDirectory;
            if (!Directory.Exists(dir))
            {
                return results;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.EnumerateFiles(dir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                GameInputMapping mapping = TryReadFile(file);
                if (mapping == null || string.IsNullOrWhiteSpace(mapping.GameGuid))
                {
                    continue;
                }

                if (seen.Add(mapping.GameGuid))
                {
                    results.Add(mapping);
                }
            }

            return results;
        }

        /// <summary>Saves <paramref name="mapping"/> as formatted UTF-8 JSON inside <see cref="MappingsDirectory"/>.</summary>
        public static string Save(GameInputMapping mapping)
        {
            if (mapping == null)
            {
                throw new ArgumentNullException(nameof(mapping));
            }

            mapping.Normalize();
            if (string.IsNullOrWhiteSpace(mapping.GameGuid))
            {
                throw new ArgumentException("GameGuid is required.", nameof(mapping));
            }

            Directory.CreateDirectory(MappingsDirectory);
            string path = GetFilePath(mapping.GameGuid);
            string json = JsonConvert.SerializeObject(mapping, SerializerSettings);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, json, new System.Text.UTF8Encoding(false));
            if (File.Exists(path))
            {
                File.Delete(path);
            }
            File.Move(tmp, path);
            return path;
        }

        /// <summary>Deletes the saved mapping for <paramref name="gameGuid"/> if present.</summary>
        public static bool Delete(string gameGuid)
        {
            if (string.IsNullOrWhiteSpace(gameGuid))
            {
                return false;
            }

            bool deleted = false;
            string directPath = GetFilePath(gameGuid);
            if (File.Exists(directPath))
            {
                File.Delete(directPath);
                deleted = true;
            }

            string dir = MappingsDirectory;
            if (Directory.Exists(dir))
            {
                foreach (string file in Directory.EnumerateFiles(dir, "*.json").ToList())
                {
                    GameInputMapping candidate = TryReadFile(file);
                    if (candidate != null && string.Equals(candidate.GameGuid, gameGuid, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(file);
                        deleted = true;
                    }
                }
            }

            return deleted;
        }

        /// <summary>Serializes a mapping to shareable JSON text.</summary>
        public static string Serialize(GameInputMapping mapping)
        {
            mapping.Normalize();
            return JsonConvert.SerializeObject(mapping, SerializerSettings);
        }

        /// <summary>Parses a shareable JSON string into a normalized <see cref="GameInputMapping"/>.</summary>
        public static GameInputMapping Deserialize(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new ArgumentException("Mapping JSON is empty.", nameof(json));
            }

            GameInputMapping mapping = JsonConvert.DeserializeObject<GameInputMapping>(json);
            if (mapping == null)
            {
                throw new InvalidDataException("Invalid input mapping JSON.");
            }

            mapping.Normalize();
            return mapping;
        }

        /// <summary>
        /// Captures the handler's original defaults once, restores them, and applies any saved JSON mapping for <paramref name="gen"/>.
        /// Returns the applied mapping, or null if no JSON file exists for this game's GUID.
        /// </summary>
        public static GameInputMapping ApplyToGame(GenericGameInfo gen)
        {
            if (gen == null || gen.ProtoInput == null)
            {
                return null;
            }

            GameInputMapping mapping = Load(gen.GUID);
            if (mapping == null)
            {
                // Only restore defaults if we previously applied a custom JSON override on this handler object;
                // otherwise leave Game.ProtoInput untouched so dynamic changes made inside Game.Play() are preserved.
                if (DefaultSnapshots.TryGetValue(gen, out HandlerTranslationSnapshot existing) && existing.HasAppliedOverride)
                {
                    existing.Restore(gen);
                    existing.HasAppliedOverride = false;
                }

                return null;
            }

            HandlerTranslationSnapshot defaults = DefaultSnapshots.GetValue(gen, g => HandlerTranslationSnapshot.Capture(g));
            if (defaults.HasAppliedOverride)
            {
                defaults.Restore(gen);
            }

            defaults.HasAppliedOverride = true;

            ProtoInputOptions p = gen.ProtoInput;
            switch (mapping.Mode)
            {
                case InputTranslationMode.ControllerToKbm:
                    p.TranslateXinputtoMKB = true;
                    p.TranslateMKBtoXinput = false;
                    EnsureProtoInputHooksForControllerToKbm(p);
                    break;

                case InputTranslationMode.KbmToController:
                    p.TranslateMKBtoXinput = true;
                    p.TranslateXinputtoMKB = false;
                    EnsureProtoInputHooksForKbmToController(p);
                    break;

                case InputTranslationMode.Disabled:
                    p.TranslateXinputtoMKB = false;
                    p.TranslateMKBtoXinput = false;
                    return mapping;

                case InputTranslationMode.HandlerDefault:
                default:
                    // Keep handler defaults for TranslateXinputtoMKB / TranslateMKBtoXinput.
                    break;
            }

            if (p.TranslateXinputtoMKB || p.TranslateMKBtoXinput)
            {
                ApplyBindings(p, mapping);
            }

            return mapping;
        }

        /// <summary>Returns the handler's original (pre-override) translation flags for UI display.</summary>
        public static (bool HandlerControllerToKbm, bool HandlerKbmToController) GetHandlerDefaults(GenericGameInfo gen)
        {
            if (gen == null || gen.ProtoInput == null)
            {
                return (false, false);
            }

            if (DefaultSnapshots.TryGetValue(gen, out HandlerTranslationSnapshot defaults))
            {
                return (defaults.TranslateXinputtoMKB, defaults.TranslateMKBtoXinput);
            }

            return (gen.ProtoInput.TranslateXinputtoMKB, gen.ProtoInput.TranslateMKBtoXinput);
        }

        private static void EnsureProtoInputHooksForControllerToKbm(ProtoInputOptions p)
        {
            if (!p.InjectStartup && !p.InjectRuntime_EasyHookMethod && !p.InjectRuntime_EasyHookStealthMethod && !p.InjectRuntime_RemoteLoadMethod)
            {
                p.InjectRuntime_EasyHookMethod = true;
            }

            p.RegisterRawInputHook = true;
            p.GetRawInputDataHook = true;
            p.MessageFilterHook = true;
            p.GetCursorPosHook = true;
            p.SetCursorPosHook = true;
            p.GetKeyStateHook = true;
            p.GetAsyncKeyStateHook = true;
            p.GetKeyboardStateHook = true;
            p.CursorVisibilityHook = true;
            p.ClipCursorHook = true;
            p.FocusHooks = true;
            p.RawInputFilter = true;
            p.MouseMoveFilter = true;
            p.MouseActivateFilter = true;
            p.WindowActivateFilter = true;
            p.WindowActvateAppFilter = true;
            p.MouseWheelFilter = true;
            p.MouseButtonFilter = true;
            p.KeyboardButtonFilter = true;
            p.SendMouseWheelMessages = true;
            p.SendMouseButtonMessages = true;
            p.SendMouseMovementMessages = true;
            p.SendKeyboardButtonMessages = true;
            if (p.DrawFakeCursor == 0)
            {
                p.DrawFakeCursor = DrawFakeCursor.True;
            }
        }

        private static void EnsureProtoInputHooksForKbmToController(ProtoInputOptions p)
        {
            if (!p.InjectStartup && !p.InjectRuntime_EasyHookMethod && !p.InjectRuntime_EasyHookStealthMethod && !p.InjectRuntime_RemoteLoadMethod)
            {
                p.InjectRuntime_EasyHookMethod = true;
            }

            p.XinputHook = true;
            p.RegisterRawInputHook = true;
            p.GetRawInputDataHook = true;
            p.MessageFilterHook = true;
            p.FocusHooks = true;
            p.RawInputFilter = true;
        }

        private static void ApplyBindings(ProtoInputOptions p, GameInputMapping m)
        {
            p.TranslateXSwapSticks = m.SwapSticks;
            p.TranslateXSensitivity = m.Sensitivity;
            p.TranslateXAccelration = m.Acceleration;
            p.TranslateXDeadzone = m.Deadzone;

            p.TranslateXButtonA = m.ButtonA;
            p.TranslateXButtonB = m.ButtonB;
            p.TranslateXButtonX = m.ButtonX;
            p.TranslateXButtonY = m.ButtonY;
            p.TranslateXButtonRS = m.ButtonRS;
            p.TranslateXButtonLS = m.ButtonLS;

            p.TranslateXButtonRight = m.DpadRight;
            p.TranslateXButtonLeft = m.DpadLeft;
            p.TranslateXButtonUp = m.DpadUp;
            p.TranslateXButtonDown = m.DpadDown;

            p.TranslateXStickR = m.StickR;
            p.TranslateXStickL = m.StickL;

            p.TranslateXStickRight = m.StickRight;
            p.TranslateXStickLeft = m.StickLeft;
            p.TranslateXStickUp = m.StickUp;
            p.TranslateXStickDown = m.StickDown;

            p.TranslateXButtonOption = m.ButtonOption;
            p.TranslateXButtonStart = m.ButtonStart;

            p.TranslateXScanner = m.Scanner;
            p.TranslateXShouldersNextPoint = m.ShouldersNextPoint;
            p.TranslateXAstatic = m.AStatic;
            p.TranslateXAPointClick = m.APointClick;
            p.TranslateXAPointMove = m.APointMove;
            p.TranslateXBstatic = m.BStatic;
            p.TranslateXBPointClick = m.BPointClick;
            p.TranslateXBPointMove = m.BPointMove;
            p.TranslateXXstatic = m.XStatic;
            p.TranslateXXPointClick = m.XPointClick;
            p.TranslateXXPointMove = m.XPointMove;
            p.TranslateXYstatic = m.YStatic;
            p.TranslateXYPointClick = m.YPointClick;
            p.TranslateXYPointMove = m.YPointMove;
        }

        private static GameInputMapping TryReadFile(string path)
        {
            try
            {
                string json = File.ReadAllText(path);
                GameInputMapping mapping = JsonConvert.DeserializeObject<GameInputMapping>(json);
                mapping?.Normalize();
                return mapping;
            }
            catch
            {
                return null;
            }
        }

        private static string SanitizeGuidFileName(string guid)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            string trimmed = (guid ?? "").Trim();
            var chars = trimmed.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
            string cleaned = new string(chars);
            return string.IsNullOrWhiteSpace(cleaned) ? "unknown" : cleaned;
        }

        private sealed class HandlerTranslationSnapshot
        {
            public bool TranslateXinputtoMKB;
            public bool TranslateMKBtoXinput;
            public bool InjectStartup;
            public bool InjectRuntime_EasyHookMethod;
            public bool InjectRuntime_EasyHookStealthMethod;
            public bool InjectRuntime_RemoteLoadMethod;
            public bool XinputHook;
            public bool RegisterRawInputHook;
            public bool GetRawInputDataHook;
            public bool MessageFilterHook;
            public bool GetCursorPosHook;
            public bool SetCursorPosHook;
            public bool GetKeyStateHook;
            public bool GetAsyncKeyStateHook;
            public bool GetKeyboardStateHook;
            public bool CursorVisibilityHook;
            public bool ClipCursorHook;
            public bool FocusHooks;
            public bool RawInputFilter;
            public bool MouseMoveFilter;
            public bool MouseActivateFilter;
            public bool WindowActivateFilter;
            public bool WindowActvateAppFilter;
            public bool MouseWheelFilter;
            public bool MouseButtonFilter;
            public bool KeyboardButtonFilter;
            public bool SendMouseWheelMessages;
            public bool SendMouseButtonMessages;
            public bool SendMouseMovementMessages;
            public bool SendKeyboardButtonMessages;
            public DrawFakeCursor DrawFakeCursor;
            public GameInputMapping DefaultBindings;

            public static HandlerTranslationSnapshot Capture(GenericGameInfo gen)
            {
                ProtoInputOptions p = gen.ProtoInput;
                return new HandlerTranslationSnapshot
                {
                    TranslateXinputtoMKB = p.TranslateXinputtoMKB,
                    TranslateMKBtoXinput = p.TranslateMKBtoXinput,
                    InjectStartup = p.InjectStartup,
                    InjectRuntime_EasyHookMethod = p.InjectRuntime_EasyHookMethod,
                    InjectRuntime_EasyHookStealthMethod = p.InjectRuntime_EasyHookStealthMethod,
                    InjectRuntime_RemoteLoadMethod = p.InjectRuntime_RemoteLoadMethod,
                    XinputHook = p.XinputHook,
                    RegisterRawInputHook = p.RegisterRawInputHook,
                    GetRawInputDataHook = p.GetRawInputDataHook,
                    MessageFilterHook = p.MessageFilterHook,
                    GetCursorPosHook = p.GetCursorPosHook,
                    SetCursorPosHook = p.SetCursorPosHook,
                    GetKeyStateHook = p.GetKeyStateHook,
                    GetAsyncKeyStateHook = p.GetAsyncKeyStateHook,
                    GetKeyboardStateHook = p.GetKeyboardStateHook,
                    CursorVisibilityHook = p.CursorVisibilityHook,
                    ClipCursorHook = p.ClipCursorHook,
                    FocusHooks = p.FocusHooks,
                    RawInputFilter = p.RawInputFilter,
                    MouseMoveFilter = p.MouseMoveFilter,
                    MouseActivateFilter = p.MouseActivateFilter,
                    WindowActivateFilter = p.WindowActivateFilter,
                    WindowActvateAppFilter = p.WindowActvateAppFilter,
                    MouseWheelFilter = p.MouseWheelFilter,
                    MouseButtonFilter = p.MouseButtonFilter,
                    KeyboardButtonFilter = p.KeyboardButtonFilter,
                    SendMouseWheelMessages = p.SendMouseWheelMessages,
                    SendMouseButtonMessages = p.SendMouseButtonMessages,
                    SendMouseMovementMessages = p.SendMouseMovementMessages,
                    SendKeyboardButtonMessages = p.SendKeyboardButtonMessages,
                    DrawFakeCursor = p.DrawFakeCursor,
                    DefaultBindings = GameInputMapping.FromHandlerDefaults(gen),
                };
            }

            public bool HasAppliedOverride;

            public void Restore(GenericGameInfo gen)
            {
                ProtoInputOptions p = gen.ProtoInput;
                p.TranslateXinputtoMKB = TranslateXinputtoMKB;
                p.TranslateMKBtoXinput = TranslateMKBtoXinput;
                p.InjectStartup = InjectStartup;
                p.InjectRuntime_EasyHookMethod = InjectRuntime_EasyHookMethod;
                p.InjectRuntime_EasyHookStealthMethod = InjectRuntime_EasyHookStealthMethod;
                p.InjectRuntime_RemoteLoadMethod = InjectRuntime_RemoteLoadMethod;
                p.XinputHook = XinputHook;
                p.RegisterRawInputHook = RegisterRawInputHook;
                p.GetRawInputDataHook = GetRawInputDataHook;
                p.MessageFilterHook = MessageFilterHook;
                p.GetCursorPosHook = GetCursorPosHook;
                p.SetCursorPosHook = SetCursorPosHook;
                p.GetKeyStateHook = GetKeyStateHook;
                p.GetAsyncKeyStateHook = GetAsyncKeyStateHook;
                p.GetKeyboardStateHook = GetKeyboardStateHook;
                p.CursorVisibilityHook = CursorVisibilityHook;
                p.ClipCursorHook = ClipCursorHook;
                p.FocusHooks = FocusHooks;
                p.RawInputFilter = RawInputFilter;
                p.MouseMoveFilter = MouseMoveFilter;
                p.MouseActivateFilter = MouseActivateFilter;
                p.WindowActivateFilter = WindowActivateFilter;
                p.WindowActvateAppFilter = WindowActvateAppFilter;
                p.MouseWheelFilter = MouseWheelFilter;
                p.MouseButtonFilter = MouseButtonFilter;
                p.KeyboardButtonFilter = KeyboardButtonFilter;
                p.SendMouseWheelMessages = SendMouseWheelMessages;
                p.SendMouseButtonMessages = SendMouseButtonMessages;
                p.SendMouseMovementMessages = SendMouseMovementMessages;
                p.SendKeyboardButtonMessages = SendKeyboardButtonMessages;
                p.DrawFakeCursor = DrawFakeCursor;
                ApplyBindings(p, DefaultBindings);
            }
        }
    }
}
