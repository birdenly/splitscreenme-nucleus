using System;
using System.Collections.Generic;
using System.Linq;

namespace Nucleus.Coop.Host
{
    /// <summary>Command-line options of NucleusCoop.exe, parsed once in <c>Program.RunApplication</c>.</summary>
    public static class HostStartup
    {
        /// <summary>
        /// Used to open the WinForms interface (MainForm), which has been removed. Still accepted so old shortcuts keep
        /// working: it is logged and ignored.
        /// </summary>
        public const string LegacyUiSwitch = "--legacy-ui";

        /// <summary>Game GUID (or name) to open or launch at startup. Null when absent.</summary>
        public static string GameId { get; private set; }

        /// <summary>Profile number to load and auto-play (0 when not specified).</summary>
        public static int ProfileId { get; private set; }

        /// <summary>Profile title to load and auto-play when <see cref="ProfileId"/> was given as a name.</summary>
        public static string ProfileTitle { get; private set; }

        /// <summary>Preset name for 3rd-party / default launches without a saved profile (e.g. "auto", "2p-horizontal", "4p-grid").</summary>
        public static string Preset { get; private set; }

        /// <summary>Explicit player count override for preset/default launches (0 when not specified).</summary>
        public static int Players { get; private set; }

        /// <summary>Explicit layout override for preset/default launches.</summary>
        public static string Layout { get; private set; }

        /// <summary>Game GUID to discover on the LAN before a CLI launch.</summary>
        public static string LanCheckGameId { get; private set; }

        /// <summary>When true, enables Steam Bridge (playtime and achievement sync) for the launch; aborts if Steam is not running.</summary>
        public static bool SteamBridge { get; private set; }

        /// <summary>True when a game was passed on the command line.</summary>
        public static bool IsCliLaunch => !string.IsNullOrWhiteSpace(GameId);

        /// <summary>True when Nucleus should launch directly into a profile or preset without showing the main UI.</summary>
        public static bool IsAutoLaunch =>
            IsCliLaunch &&
            (ProfileId > 0 ||
             !string.IsNullOrWhiteSpace(ProfileTitle) ||
             !string.IsNullOrWhiteSpace(Preset) ||
             Players > 0 ||
             !string.IsNullOrWhiteSpace(Layout) ||
             !string.IsNullOrWhiteSpace(LanCheckGameId));

        /// <summary>The arguments without the host switches, in their original order (passed on by a restart as administrator).</summary>
        internal static string[] ForwardedArgs { get; private set; } = new string[0];

        internal static void Parse(string[] args)
        {
            args = args ?? new string[0];

            if (args.Any(IsLegacyUiSwitch))
            {
                HostLog.Info($"Ignoring {LegacyUiSwitch}: the previous interface has been removed, starting the web UI.");
            }

            ForwardedArgs = args.Where(a => !IsLegacyUiSwitch(a)).ToArray();

            GameId = null;
            ProfileId = 0;
            ProfileTitle = null;
            Preset = null;
            Players = 0;
            Layout = null;
            LanCheckGameId = null;
            SteamBridge = false;

            List<string> positional = new List<string>();

            for (int i = 0; i < ForwardedArgs.Length; i++)
            {
                string raw = ForwardedArgs[i];
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                string arg = raw.ToLowerInvariant();
                string next = i + 1 < ForwardedArgs.Length ? ForwardedArgs[i + 1] : null;

                switch (arg)
                {
                    case "--game":
                    case "-g":
                        if (next != null) { GameId = next; i++; }
                        break;
                    case "--profile":
                    case "-p":
                        if (next != null)
                        {
                            if (int.TryParse(next, out int id) && id > 0)
                            {
                                ProfileId = id;
                            }
                            else if (!string.IsNullOrWhiteSpace(next))
                            {
                                ProfileTitle = next.Trim();
                            }
                            i++;
                        }
                        break;
                    case "--preset":
                        if (next != null) { Preset = next.Trim(); i++; }
                        break;
                    case "--players":
                        if (next != null && int.TryParse(next, out int count) && count > 0)
                        {
                            Players = count;
                            i++;
                        }
                        break;
                    case "--layout":
                        if (next != null) { Layout = next.Trim(); i++; }
                        break;
                    case "--lan-check":
                        if (next != null) { LanCheckGameId = next.Trim(); i++; }
                        break;
                    case "--steam-bridge":
                        SteamBridge = true;
                        break;
                    default:
                        if (!raw.StartsWith("-", StringComparison.Ordinal))
                        {
                            positional.Add(raw);
                        }
                        break;
                }
            }

            if (string.IsNullOrWhiteSpace(GameId) && positional.Count > 0)
            {
                GameId = positional[0];
            }

            if (string.IsNullOrWhiteSpace(GameId) && !string.IsNullOrWhiteSpace(LanCheckGameId))
            {
                GameId = LanCheckGameId;
            }

            if (IsCliLaunch)
            {
                Nucleus.Gaming.GenericGameHandler.CliLaunchCommand = string.Join(" ", ForwardedArgs);
            }
        }

        private static bool IsLegacyUiSwitch(string arg) => string.Equals(arg, LegacyUiSwitch, StringComparison.OrdinalIgnoreCase);
    }
}
