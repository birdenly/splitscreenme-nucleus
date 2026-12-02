using System;
using System.IO;
using Nucleus.Gaming;
using Nucleus.Gaming.Coop.InputManagement;
using Nucleus.Gaming.Coop.ProtoInput;
using Xunit;

namespace Nucleus.Coop.Services.Tests.Settings;

public sealed class InputMappingStoreTests : IDisposable
{
    private readonly string tempDir;

    public InputMappingStoreTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), "nucleus-mappings-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        InputMappingStore.CustomMappingsDirectory = tempDir;
    }

    public void Dispose()
    {
        InputMappingStore.CustomMappingsDirectory = null;
        try
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public void Save_Load_And_Delete_RoundTrips_By_GameGuid()
    {
        var mapping = new GameInputMapping
        {
            GameGuid = "TestGame-1234",
            GameName = "Test Game",
            Mode = InputTranslationMode.ControllerToKbm,
            SwapSticks = true,
            Sensitivity = 25,
            Acceleration = 8,
            Deadzone = 3,
            ButtonA = 0x20, // Space
            ButtonB = 0x10, // Shift
            StickUp = 0x57,
            Scanner = true,
            APointClick = true,
        };

        string savedPath = InputMappingStore.Save(mapping);
        Assert.True(File.Exists(savedPath));
        Assert.Equal("TestGame-1234.json", Path.GetFileName(savedPath));

        GameInputMapping? loaded = InputMappingStore.Load("TestGame-1234");
        Assert.NotNull(loaded);
        Assert.Equal("TestGame-1234", loaded!.GameGuid);
        Assert.Equal("Test Game", loaded.GameName);
        Assert.Equal(InputTranslationMode.ControllerToKbm, loaded.Mode);
        Assert.True(loaded.SwapSticks);
        Assert.Equal(25, loaded.Sensitivity);
        Assert.Equal(8, loaded.Acceleration);
        Assert.Equal(3, loaded.Deadzone);
        Assert.Equal(0x20, loaded.ButtonA);
        Assert.Equal(0x10, loaded.ButtonB);
        Assert.True(loaded.Scanner);
        Assert.True(loaded.APointClick);

        Assert.True(InputMappingStore.Delete("TestGame-1234"));
        Assert.Null(InputMappingStore.Load("TestGame-1234"));
    }

    [Fact]
    public void Load_Matches_Shared_Json_With_Custom_Filename_By_Internal_GameGuid()
    {
        var shared = new GameInputMapping
        {
            GameGuid = "EldenRing-GUID",
            GameName = "Elden Ring",
            Mode = InputTranslationMode.KbmToController,
            ButtonA = 0x46, // F
        };

        File.WriteAllText(Path.Combine(tempDir, "friends-elden-ring-config.json"), InputMappingStore.Serialize(shared));

        GameInputMapping? loaded = InputMappingStore.Load("EldenRing-GUID");
        Assert.NotNull(loaded);
        Assert.Equal(InputTranslationMode.KbmToController, loaded!.Mode);
        Assert.Equal(0x46, loaded.ButtonA);
    }

    private static GenericGameInfo CreateGame(string guid, string name, ProtoInputOptions? proto = null, bool multiKbm = false)
    {
        var gen = (GenericGameInfo)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(GenericGameInfo));
        gen.GUID = guid;
        gen.GameName = name;
        gen.SupportsMultipleKeyboardsAndMice = multiKbm;
        gen.ProtoInput = proto ?? new ProtoInputOptions();
        return gen;
    }

    [Fact]
    public void ApplyToGame_Enables_ControllerToKbm_And_Restores_HandlerDefaults_On_Delete()
    {
        GenericGameInfo gen = CreateGame(
            "KbmOnly-Game",
            "KBM Only Game",
            new ProtoInputOptions
            {
                TranslateXinputtoMKB = false,
                TranslateMKBtoXinput = false,
                TranslateXButtonA = 0x52,
            },
            multiKbm: true);

        InputMappingStore.Save(new GameInputMapping
        {
            GameGuid = "KbmOnly-Game",
            Mode = InputTranslationMode.ControllerToKbm,
            ButtonA = 0x20,
            Sensitivity = 30,
        });

        GameInputMapping? applied = InputMappingStore.ApplyToGame(gen);
        Assert.NotNull(applied);
        Assert.True(gen.ProtoInput.TranslateXinputtoMKB);
        Assert.False(gen.ProtoInput.TranslateMKBtoXinput);
        Assert.True(gen.ProtoInput.InjectRuntime_EasyHookMethod);
        Assert.Equal(0x20, gen.ProtoInput.TranslateXButtonA);
        Assert.Equal(30, gen.ProtoInput.TranslateXSensitivity);

        // Deleting the JSON and re-applying must restore the handler's clean original defaults.
        InputMappingStore.Delete("KbmOnly-Game");
        Assert.Null(InputMappingStore.ApplyToGame(gen));
        Assert.False(gen.ProtoInput.TranslateXinputtoMKB);
        Assert.False(gen.ProtoInput.InjectRuntime_EasyHookMethod);
        Assert.Equal(0x52, gen.ProtoInput.TranslateXButtonA);
    }

    [Fact]
    public void ApplyToGame_Enables_KbmToController_With_XinputHook()
    {
        GenericGameInfo gen = CreateGame("PadOnly-Game", "Pad Only Game");

        InputMappingStore.Save(new GameInputMapping
        {
            GameGuid = "PadOnly-Game",
            Mode = InputTranslationMode.KbmToController,
            ButtonB = 0x51,
            Deadzone = 2,
        });

        InputMappingStore.ApplyToGame(gen);
        Assert.True(gen.ProtoInput.TranslateMKBtoXinput);
        Assert.False(gen.ProtoInput.TranslateXinputtoMKB);
        Assert.True(gen.ProtoInput.XinputHook);
        Assert.True(gen.ProtoInput.InjectRuntime_EasyHookMethod);
        Assert.Equal(0x51, gen.ProtoInput.TranslateXButtonB);
        Assert.Equal(2, gen.ProtoInput.TranslateXDeadzone);
    }

    [Fact]
    public void Normalize_Clamps_OutOfRange_Values()
    {
        var m = InputMappingStore.Deserialize("{\"gameGuid\":\"G1\",\"sensitivity\":999,\"acceleration\":-5,\"deadzone\":50,\"buttonA\":999}");
        Assert.Equal(100, m.Sensitivity);
        Assert.Equal(1, m.Acceleration);
        Assert.Equal(10, m.Deadzone);
        Assert.Equal(0, m.ButtonA);
    }
}
