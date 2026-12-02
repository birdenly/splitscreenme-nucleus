using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Nucleus.Bridge;
using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services.Startup;
using Nucleus.Gaming;
using Nucleus.Gaming.Coop;
using Nucleus.Gaming.Coop.Generic;
using Nucleus.Gaming.Coop.InputManagement;

namespace Nucleus.Coop.Services.Settings;

/// <summary>
/// Manages per-game ProtoInput translation mappings (<c>&lt;NucleusInstallRoot&gt;\mappings\&lt;GUID&gt;.json</c>)
/// for the Settings UI, linking each shareable JSON file by game GUID.
/// </summary>
internal static class InputMappingsManager
{
    public static InputMappingsResponse List(NucleusCore core)
    {
        try
        {
            Directory.CreateDirectory(InputMappingStore.MappingsDirectory);
        }
        catch
        {
        }

        var response = new InputMappingsResponse
        {
            MappingsFolder = InputMappingStore.MappingsDirectory,
        };

        var savedByGuid = InputMappingStore.ListAll()
            .ToDictionary(m => m.GameGuid, m => m, StringComparer.OrdinalIgnoreCase);

        var seenGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        GameManager? gm = GameManager.Instance;
        if (gm != null)
        {
            // Include every game in the user's library (plus installed handlers so users can configure before adding exe if desired).
            IEnumerable<GenericGameInfo> games = gm.User?.Games != null && gm.User.Games.Count > 0
                ? gm.User.Games.Where(u => u?.Game != null).Select(u => u.Game)
                : gm.Games.Values;

            foreach (GenericGameInfo gen in games.OrderBy(g => g.GameName, StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(gen.GUID) || !seenGuids.Add(gen.GUID))
                {
                    continue;
                }

                bool hasCustom = savedByGuid.TryGetValue(gen.GUID, out GameInputMapping? saved);
                (bool handlerC2K, bool handlerK2C) = InputMappingStore.GetHandlerDefaults(gen);

                bool nativeGamepads = gen.Hook.DInputEnabled || gen.Hook.XInputEnabled || gen.Hook.XInputReroute ||
                                      gen.Hook.SDL2Enabled || gen.Hook.SDL3Enabled ||
                                      gen.ProtoInput.XinputHook || gen.ProtoInput.DinputDeviceHook;
                bool nativeKbm = gen.SupportsKeyboard || gen.SupportsMultipleKeyboardsAndMice;

                GameInputMapping effective = hasCustom && saved != null
                    ? saved
                    : GameInputMapping.FromHandlerDefaults(gen);

                if (string.IsNullOrWhiteSpace(effective.GameName))
                {
                    effective.GameName = gen.GameName ?? "";
                }

                response.Games.Add(new InputMappingGameEntry
                {
                    GameId = gen.GUID,
                    GameName = gen.GameName ?? gen.GUID,
                    HasCustomMapping = hasCustom,
                    HandlerControllerToKbm = handlerC2K,
                    HandlerKbmToController = handlerK2C,
                    IsKbmOnly = nativeKbm && !nativeGamepads,
                    IsControllerOnly = nativeGamepads && !nativeKbm,
                    Mapping = ToDto(effective),
                });
            }
        }

        // Also include any saved JSON files in mappings\ whose game isn't currently in the user's library.
        foreach (GameInputMapping orphan in savedByGuid.Values.OrderBy(m => m.GameName, StringComparer.OrdinalIgnoreCase))
        {
            if (seenGuids.Add(orphan.GameGuid))
            {
                response.Games.Add(new InputMappingGameEntry
                {
                    GameId = orphan.GameGuid,
                    GameName = string.IsNullOrWhiteSpace(orphan.GameName) ? orphan.GameGuid : orphan.GameName,
                    HasCustomMapping = true,
                    Mapping = ToDto(orphan),
                });
            }
        }

        return response;
    }

    public static SaveInputMappingResult Save(NucleusCore core, GameInputMappingDto dto)
    {
        if (dto == null || string.IsNullOrWhiteSpace(dto.GameGuid))
        {
            throw new BridgeException(BridgeErrorKind.InvalidParams, "gameGuid is required.");
        }

        GameInputMapping model = FromDto(dto);
        GenericGameInfo? gen = FindGame(core, model.GameGuid);
        if (gen != null && string.IsNullOrWhiteSpace(model.GameName))
        {
            model.GameName = gen.GameName ?? "";
        }

        string filePath = InputMappingStore.Save(model);

        if (gen != null)
        {
            InputMappingStore.ApplyToGame(gen);
        }

        core.Events.Emit(new SettingsChanged { Keys = { "inputMappings" } });
        return new SaveInputMappingResult
        {
            Mapping = ToDto(model),
            FilePath = filePath,
        };
    }

    public static GameInputMappingDto Delete(NucleusCore core, string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
        {
            throw new BridgeException(BridgeErrorKind.InvalidParams, "gameId is required.");
        }

        InputMappingStore.Delete(gameId);

        GenericGameInfo? gen = FindGame(core, gameId);
        if (gen != null)
        {
            InputMappingStore.ApplyToGame(gen);
        }

        core.Events.Emit(new SettingsChanged { Keys = { "inputMappings" } });
        GameInputMapping fallback = gen != null
            ? GameInputMapping.FromHandlerDefaults(gen)
            : new GameInputMapping { GameGuid = gameId };
        return ToDto(fallback);
    }

    public static SaveInputMappingResult Import(NucleusCore core, ImportInputMappingRequest request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Json))
        {
            throw new BridgeException(BridgeErrorKind.InvalidParams, "json is required.");
        }

        GameInputMapping parsed;
        try
        {
            parsed = InputMappingStore.Deserialize(request.Json);
        }
        catch (Exception ex)
        {
            throw new BridgeException(BridgeErrorKind.InvalidParams, $"Invalid mapping JSON: {ex.Message}");
        }

        if (!string.IsNullOrWhiteSpace(request.GameId))
        {
            parsed.GameGuid = request.GameId!.Trim();
        }

        if (string.IsNullOrWhiteSpace(parsed.GameGuid))
        {
            throw new BridgeException(BridgeErrorKind.InvalidParams, "Imported JSON does not specify a gameGuid and no game was selected.");
        }

        GenericGameInfo? gen = FindGame(core, parsed.GameGuid);
        if (gen != null)
        {
            parsed.GameName = gen.GameName ?? parsed.GameName;
        }

        string filePath = InputMappingStore.Save(parsed);
        if (gen != null)
        {
            InputMappingStore.ApplyToGame(gen);
        }

        core.Events.Emit(new SettingsChanged { Keys = { "inputMappings" } });
        return new SaveInputMappingResult
        {
            Mapping = ToDto(parsed),
            FilePath = filePath,
        };
    }

    public static ExportInputMappingResult Export(NucleusCore core, string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
        {
            throw new BridgeException(BridgeErrorKind.InvalidParams, "gameId is required.");
        }

        GenericGameInfo? gen = FindGame(core, gameId);
        GameInputMapping mapping = InputMappingStore.Load(gameId)
            ?? (gen != null ? GameInputMapping.FromHandlerDefaults(gen) : new GameInputMapping { GameGuid = gameId });

        if (gen != null && string.IsNullOrWhiteSpace(mapping.GameName))
        {
            mapping.GameName = gen.GameName ?? "";
        }

        string fileName = Path.GetFileName(InputMappingStore.GetFilePath(mapping.GameGuid));
        return new ExportInputMappingResult
        {
            FileName = fileName,
            Json = InputMappingStore.Serialize(mapping),
        };
    }

    private static GenericGameInfo? FindGame(NucleusCore core, string gameGuid)
    {
        GameManager? gm = GameManager.Instance;
        if (gm == null)
        {
            return null;
        }

        if (gm.Games.TryGetValue(gameGuid, out GenericGameInfo? direct))
        {
            return direct;
        }

        return gm.User?.Games?.FirstOrDefault(u => u?.Game != null && string.Equals(u.Game.GUID, gameGuid, StringComparison.OrdinalIgnoreCase))?.Game;
    }

    internal static GameInputMappingDto ToDto(GameInputMapping m) => new GameInputMappingDto
    {
        GameGuid = m.GameGuid,
        GameName = m.GameName,
        Mode = ModeToString(m.Mode),
        SwapSticks = m.SwapSticks,
        Sensitivity = m.Sensitivity,
        Acceleration = m.Acceleration,
        Deadzone = m.Deadzone,
        ButtonA = m.ButtonA,
        ButtonB = m.ButtonB,
        ButtonX = m.ButtonX,
        ButtonY = m.ButtonY,
        ButtonRS = m.ButtonRS,
        ButtonLS = m.ButtonLS,
        DpadRight = m.DpadRight,
        DpadLeft = m.DpadLeft,
        DpadUp = m.DpadUp,
        DpadDown = m.DpadDown,
        StickR = m.StickR,
        StickL = m.StickL,
        StickRight = m.StickRight,
        StickLeft = m.StickLeft,
        StickUp = m.StickUp,
        StickDown = m.StickDown,
        ButtonOption = m.ButtonOption,
        ButtonStart = m.ButtonStart,
        Scanner = m.Scanner,
        ShouldersNextPoint = m.ShouldersNextPoint,
        AStatic = m.AStatic,
        APointClick = m.APointClick,
        APointMove = m.APointMove,
        BStatic = m.BStatic,
        BPointClick = m.BPointClick,
        BPointMove = m.BPointMove,
        XStatic = m.XStatic,
        XPointClick = m.XPointClick,
        XPointMove = m.XPointMove,
        YStatic = m.YStatic,
        YPointClick = m.YPointClick,
        YPointMove = m.YPointMove,
    };

    internal static GameInputMapping FromDto(GameInputMappingDto d) => new GameInputMapping
    {
        GameGuid = d.GameGuid ?? "",
        GameName = d.GameName ?? "",
        Mode = ParseMode(d.Mode),
        SwapSticks = d.SwapSticks,
        Sensitivity = d.Sensitivity,
        Acceleration = d.Acceleration,
        Deadzone = d.Deadzone,
        ButtonA = d.ButtonA,
        ButtonB = d.ButtonB,
        ButtonX = d.ButtonX,
        ButtonY = d.ButtonY,
        ButtonRS = d.ButtonRS,
        ButtonLS = d.ButtonLS,
        DpadRight = d.DpadRight,
        DpadLeft = d.DpadLeft,
        DpadUp = d.DpadUp,
        DpadDown = d.DpadDown,
        StickR = d.StickR,
        StickL = d.StickL,
        StickRight = d.StickRight,
        StickLeft = d.StickLeft,
        StickUp = d.StickUp,
        StickDown = d.StickDown,
        ButtonOption = d.ButtonOption,
        ButtonStart = d.ButtonStart,
        Scanner = d.Scanner,
        ShouldersNextPoint = d.ShouldersNextPoint,
        AStatic = d.AStatic,
        APointClick = d.APointClick,
        APointMove = d.APointMove,
        BStatic = d.BStatic,
        BPointClick = d.BPointClick,
        BPointMove = d.BPointMove,
        XStatic = d.XStatic,
        XPointClick = d.XPointClick,
        XPointMove = d.XPointMove,
        YStatic = d.YStatic,
        YPointClick = d.YPointClick,
        YPointMove = d.YPointMove,
    };

    private static string ModeToString(InputTranslationMode mode) => mode switch
    {
        InputTranslationMode.ControllerToKbm => "controllerToKbm",
        InputTranslationMode.KbmToController => "kbmToController",
        InputTranslationMode.Disabled => "disabled",
        _ => "handlerDefault",
    };

    private static InputTranslationMode ParseMode(string? mode) => (mode ?? "").Trim().ToLowerInvariant() switch
    {
        "controllertokbm" => InputTranslationMode.ControllerToKbm,
        "kbmtocontroller" => InputTranslationMode.KbmToController,
        "disabled" => InputTranslationMode.Disabled,
        _ => InputTranslationMode.HandlerDefault,
    };
}
