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

        string normalizedPreset = (preset ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(normalizedPreset) &&
            !string.Equals(normalizedPreset, "auto", StringComparison.OrdinalIgnoreCase))
        {
            ScreenLayout? parsedPreset = ParseLayout(normalizedPreset);
            if (parsedPreset.HasValue)
            {
                layout = parsedPreset.Value;
                targetPlayers = DefaultPlayersForLayout(parsedPreset.Value);
            }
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

    /// <summary>Parses an official <see cref="ScreenLayout"/> name (excluding <see cref="ScreenLayout.Manual"/>).</summary>
    public static ScreenLayout? ParseLayout(string value)
    {
        if (Enum.TryParse(value.Trim(), ignoreCase: true, out ScreenLayout parsed) && parsed != ScreenLayout.Manual)
        {
            return parsed;
        }

        return null;
    }

    private static int DefaultPlayersForLayout(ScreenLayout layout)
    {
        switch (layout)
        {
            case ScreenLayout.FullScreen: return 1;
            case ScreenLayout.DualHorizontal:
            case ScreenLayout.DualVertical: return 2;
            case ScreenLayout.FourPlayers: return 4;
            case ScreenLayout.SixPlayers: return 6;
            case ScreenLayout.EightPlayers: return 8;
            case ScreenLayout.SixteenPlayers: return 16;
            default: return 0; // Custom: fall back to availableDevices or --players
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
