using System;
using Nucleus.Bridge.Contracts;

namespace Nucleus.Coop.Services.Setup;

/// <summary>
/// Resolves CLI preset/layout/player options into a concrete <see cref="ScreenLayout"/> and target player count
/// so 3rd-party launchers can start games with sensible defaults without a pre-existing saved profile.
/// </summary>
public static class CliPresetResolver
{
    /// <summary>Resolved layout and target player count for a CLI preset launch.</summary>
    public readonly struct ResolvedPreset
    {
        public ResolvedPreset(ScreenLayout layout, int targetPlayers)
        {
            Layout = layout;
            TargetPlayers = targetPlayers;
        }

        public ScreenLayout Layout { get; }
        public int TargetPlayers { get; }
    }

    /// <summary>
    /// Resolves <paramref name="preset"/>, <paramref name="layoutOverride"/>, and <paramref name="playersOverride"/>
    /// against the number of available assignable devices.
    /// </summary>
    public static ResolvedPreset Resolve(string? preset, string? layoutOverride, int playersOverride, int availableDevices)
    {
        ScreenLayout? layout = null;
        int targetPlayers = 0;

        string normalizedPreset = (preset ?? string.Empty).Trim().ToLowerInvariant();
        switch (normalizedPreset)
        {
            case "1p":
            case "fullscreen":
            case "full":
                layout = ScreenLayout.FullScreen;
                targetPlayers = 1;
                break;
            case "2p":
            case "2p-horizontal":
            case "2h":
            case "horizontal":
                layout = ScreenLayout.DualHorizontal;
                targetPlayers = 2;
                break;
            case "2p-vertical":
            case "2v":
            case "vertical":
                layout = ScreenLayout.DualVertical;
                targetPlayers = 2;
                break;
            case "3p":
                layout = ScreenLayout.FourPlayers;
                targetPlayers = 3;
                break;
            case "4p":
            case "4p-grid":
            case "grid":
                layout = ScreenLayout.FourPlayers;
                targetPlayers = 4;
                break;
            case "6p":
                layout = ScreenLayout.SixPlayers;
                targetPlayers = 6;
                break;
            case "8p":
                layout = ScreenLayout.EightPlayers;
                targetPlayers = 8;
                break;
            case "16p":
                layout = ScreenLayout.SixteenPlayers;
                targetPlayers = 16;
                break;
            case "":
            case "auto":
            case "default":
                break;
        }

        if (!string.IsNullOrWhiteSpace(layoutOverride))
        {
            ScreenLayout? parsed = ParseLayout(layoutOverride!);
            if (parsed.HasValue)
            {
                layout = parsed.Value;
            }
        }

        if (playersOverride > 0)
        {
            targetPlayers = playersOverride;
        }

        if (targetPlayers <= 0)
        {
            targetPlayers = Math.Max(1, availableDevices);
        }

        if (!layout.HasValue)
        {
            layout = LayoutForCount(targetPlayers);
        }

        return new ResolvedPreset(layout.Value, targetPlayers);
    }

    /// <summary>Parses a CLI layout name into a <see cref="ScreenLayout"/>.</summary>
    public static ScreenLayout? ParseLayout(string value)
    {
        switch (value.Trim().ToLowerInvariant())
        {
            case "1p":
            case "fullscreen":
            case "full":
                return ScreenLayout.FullScreen;
            case "horizontal":
            case "2h":
            case "2p-horizontal":
            case "dualhorizontal":
                return ScreenLayout.DualHorizontal;
            case "vertical":
            case "2v":
            case "2p-vertical":
            case "dualvertical":
                return ScreenLayout.DualVertical;
            case "4p":
            case "four":
            case "grid":
            case "fourplayers":
                return ScreenLayout.FourPlayers;
            case "6p":
            case "six":
            case "sixplayers":
                return ScreenLayout.SixPlayers;
            case "8p":
            case "eight":
            case "eightplayers":
                return ScreenLayout.EightPlayers;
            case "16p":
            case "sixteen":
            case "sixteenplayers":
                return ScreenLayout.SixteenPlayers;
            case "custom":
                return ScreenLayout.Custom;
            default:
                return null;
        }
    }

    /// <summary>Picks the smallest standard split layout that fits <paramref name="playerCount"/> players.</summary>
    public static ScreenLayout LayoutForCount(int playerCount)
    {
        if (playerCount <= 1) return ScreenLayout.FullScreen;
        if (playerCount == 2) return ScreenLayout.DualHorizontal;
        if (playerCount <= 4) return ScreenLayout.FourPlayers;
        if (playerCount <= 6) return ScreenLayout.SixPlayers;
        if (playerCount <= 8) return ScreenLayout.EightPlayers;
        return ScreenLayout.SixteenPlayers;
    }
}
