using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services.Startup;
using Nucleus.Gaming;
using Nucleus.Gaming.App.Settings;
using Nucleus.Gaming.Coop;
using Nucleus.Gaming.Localization;

namespace Nucleus.Coop.Services.Setup
{
    /// <summary>
    /// "Before you launch" checks: game executable, handler update, the requirements of CheckGameRequirements
    /// (OneDrive Documents, game location for other-user launches, administrator rights, Nucleus location), devices and
    /// players. Blocking checks make <see cref="SetupFlow.CanPlay"/> false. Opening a setup no longer shows the old
    /// requirement message boxes: the same conditions are reported here.
    /// </summary>
    internal static class SetupChecks
    {
        public const string GameFound = "gameFound";
        public const string HandlerUpToDate = "handlerUpToDate";
        public const string OneDrive = "oneDrive";
        public const string GameLocation = "gameLocation";
        public const string Admin = "admin";
        public const string NucleusLocation = "nucleusLocation";
        public const string Devices = "devices";
        public const string Players = "players";
        public const string InputLock = "inputLock";
        public const string Overlays = "overlays";
        public const string SteamBridge = "steamBridge";

        private const string InstallLocationFaqUrl = "https://www.splitscreen.me/docs/faq/#6--where-should-i-place-the-nucleus-co-op-folder";
        private const string DevicesFaqUrl = "https://www.splitscreen.me/docs/faq/#21--why-is-my-keyboardgamepad-not-showing-in-the-nucleus-co-op-ui";

        private static readonly Lazy<bool> IsAdministrator = new Lazy<bool>(() =>
        {
            try
            {
                return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch (Exception)
            {
                return false;
            }
        });

        //Program.ForcedBadPath of Nucleus.Coop.exe (the start checks found Nucleus in an unsupported folder).
        private static readonly Lazy<bool> ForcedBadPath = new Lazy<bool>(() =>
        {
            try
            {
                FieldInfo? field = Assembly.GetEntryAssembly()?.GetType("Nucleus.Coop.Program")?.GetField("ForcedBadPath", BindingFlags.Public | BindingFlags.Static);
                return field != null && (bool)field.GetValue(null);
            }
            catch (Exception)
            {
                return false;
            }
        });

        public static List<SetupCheck> Compute(SetupSession session)
        {
            List<SetupCheck> checks = new List<SetupCheck>();
            UserGameInfo? game = session.Game;
            GenericGameInfo? gen = GameProfile.Game;

            if (game == null || gen == null)
            {
                return checks;
            }

            string exePath = game.ExePath ?? "";
            checks.Add(File.Exists(exePath)
                ? Check(GameFound, CheckState.Ok, I18n.T("host.setup.checks.gameFound.ok"), exePath)
                : Check(GameFound, CheckState.Blocking, I18n.T("host.setup.checks.gameFound.missing"), exePath, I18n.T("host.setup.checks.gameFound.action")));

            if (session.BusyChecks.Contains(HandlerUpToDate))
            {
                checks.Add(Check(HandlerUpToDate, CheckState.Busy, I18n.T("host.setup.checks.handler.updating")));
            }
            else
            {
                bool update = session.HandlerUpdater?.IsUpdateAvailable(gen.GUID) ?? gen.UpdateAvailable;
                int? latest = session.HandlerUpdater?.LatestVersion(gen.GUID);

                checks.Add(update
                    ? Check(HandlerUpToDate, CheckState.Warning, I18n.T("host.setup.checks.handler.updateAvailable"),
                        latest.HasValue ? I18n.T("host.setup.checks.handler.version", new { version = latest.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) }) : null,
                        session.HandlerUpdater != null ? I18n.T("host.setup.checks.handler.action") : null)
                    : Check(HandlerUpToDate, CheckState.Ok, I18n.T("host.setup.checks.handler.upToDate")));
            }

            bool documents = StartsWithDocuments(gen.UserProfileSavePath) || StartsWithDocuments(gen.UserProfileConfigPath) ||
                             !string.IsNullOrWhiteSpace(gen.DocumentsSavePath) || !string.IsNullOrWhiteSpace(gen.DocumentsConfigPath);

            if (Globals.IsOneDriveEnabled && gen.UseNucleusEnvironment && documents)
            {
                SetupCheck oneDrive = Check(OneDrive, CheckState.Blocking, I18n.T("host.setup.checks.oneDrive.title"), I18n.T("host.setup.checks.oneDrive.detail", new { folder = Globals.UserDocumentsRoot }));
                oneDrive.HelpUrl = HubSite.DocUrl(HubSite.OneDriveHelpPage);//the page the 2.5 startup warning links to
                checks.Add(oneDrive);
            }

            bool otherUsers = gen.LaunchAsDifferentUsers || gen.LaunchAsDifferentUsersAlt;

            if (otherUsers && (exePath.StartsWith(@"C:\Users\", StringComparison.OrdinalIgnoreCase) || exePath.StartsWith(@"C:\Windows\", StringComparison.OrdinalIgnoreCase)))
            {
                checks.Add(Check(GameLocation, CheckState.Blocking, I18n.T("host.setup.checks.gameLocation.title"), I18n.T("host.setup.checks.gameLocation.detail")));
            }

            bool needsAdmin = gen.RequiresAdmin || otherUsers || gen.ChangeIPPerInstanceAlt;

            if (needsAdmin)
            {
                checks.Add(IsAdministrator.Value
                    ? Check(Admin, CheckState.Ok, I18n.T("host.setup.checks.admin.ok"))
                    : Check(Admin, CheckState.Blocking, I18n.T("host.setup.checks.admin.needed"), I18n.T("host.setup.checks.admin.detail"), I18n.T("host.setup.checks.admin.action")));
            }

            if ((otherUsers || gen.ChangeIPPerInstanceAlt) && ForcedBadPath.Value && IsAdministrator.Value)
            {
                SetupCheck loc = Check(NucleusLocation, CheckState.Blocking, I18n.T("host.setup.checks.nucleusLocation.title"), I18n.T("host.setup.checks.nucleusLocation.detail"));
                loc.HelpUrl = InstallLocationFaqUrl;
                checks.Add(loc);
            }

            List<PlayerInfo> devices = GameProfile.Instance?.DevicesList ?? new List<PlayerInfo>();
            int physical = devices.Count(d => !DeviceIds.IsVirtual(d.HIDDeviceID?.FirstOrDefault()));

            if (physical == 0)
            {
                SetupCheck noDevices = Check(Devices, CheckState.Warning, I18n.T("host.setup.checks.devices.none"), I18n.T("host.setup.checks.devices.noneDetail"));
                noDevices.HelpUrl = DevicesFaqUrl;
                checks.Add(noDevices);
            }
            else
            {
                checks.Add(Check(Devices, CheckState.Ok, I18n.T("host.setup.checks.devices.count", new { count = physical })));
            }

            if (SetupSession.PlayersValid())
            {
                int players = GameProfile.AssignedDevices.Count;
                checks.Add(Check(Players, CheckState.Ok, I18n.T("host.setup.checks.players.count", new { count = players })));
            }
            else
            {
                checks.Add(GameProfile.Loaded
                    ? Check(Players, CheckState.Blocking, I18n.T("host.setup.checks.players.waitingForProfile"),
                        I18n.T("host.setup.checks.players.profileMatched", new { matched = GameProfile.TotalAssignedPlayers, total = GameProfile.TotalProfilePlayers }))
                    : Check(Players, CheckState.Blocking, I18n.T("host.setup.checks.players.none"), I18n.T("host.setup.checks.players.noneDetail")));
            }

            //Replaces the message box GenericGameHandler.Play showed at every launch (WebUserPrompts skips it).
            if (!App_Misc.IgnoreInputLockReminder)
            {
                checks.Add(InputLockReminder());
            }

            List<string> overlays = GetCachedOverlays();
            checks.Add(overlays.Count == 0
                ? Check(Overlays, CheckState.Ok, I18n.T("host.app.envChecks.overlays.title"), I18n.T("host.app.envChecks.overlays.ok"))
                : Check(Overlays, CheckState.Warning, I18n.T("host.app.envChecks.overlays.title"),
                    I18n.T("host.app.envChecks.overlays.warning", new { apps = string.Join(", ", overlays) }),
                    I18n.T("initialChecks.recheck")));

            if (Nucleus.Gaming.Tools.Steam.SteamBridgeManager.HasValidSteamAppId(gen))
            {
                string appId = gen.SteamID.Trim();
                bool owned = GetCachedSteamOwned(appId);
                bool enabled = Nucleus.Gaming.Tools.Steam.SteamBridgeManager.EnabledForSession;
                bool steamRunning = GetCachedSteamRunning();

                if (!enabled)
                {
                    checks.Add(Check(
                        SteamBridge,
                        CheckState.Ok,
                        I18n.T("host.setup.checks.steamBridge.compatible"),
                        owned
                            ? I18n.T("host.setup.checks.steamBridge.compatibleOwnedDetail", new { appId })
                            : I18n.T("host.setup.checks.steamBridge.compatibleNotOwnedDetail", new { appId })));
                }
                else if (!steamRunning)
                {
                    checks.Add(Check(
                        SteamBridge,
                        CheckState.Warning,
                        I18n.T("host.setup.checks.steamBridge.steamClosed"),
                        I18n.T("host.setup.checks.steamBridge.steamClosedDetail"),
                        I18n.T("initialChecks.recheck")));
                }
                else if (!owned)
                {
                    checks.Add(Check(
                        SteamBridge,
                        CheckState.Warning,
                        I18n.T("host.setup.checks.steamBridge.notOwned"),
                        I18n.T("host.setup.checks.steamBridge.notOwnedDetail", new { appId })));
                }
                else
                {
                    checks.Add(Check(
                        SteamBridge,
                        CheckState.Ok,
                        I18n.T("host.setup.checks.steamBridge.active"),
                        I18n.T("host.setup.checks.steamBridge.activeDetail", new { appId })));
                }
            }

            //blocking first, then warnings, information, busy and fine checks (stable within a state)
            return checks.Select((c, i) => (c, i)).OrderBy(x => Rank(x.c.State)).ThenBy(x => x.i).Select(x => x.c).ToList();
        }

        /// <summary>The "lock inputs" reminder, until the user turns it off ([Misc] IgnoreInputLockReminder).</summary>
        internal static SetupCheck InputLockReminder()
        {
            string key = string.IsNullOrWhiteSpace(App_Hotkeys.LockInputs) ? "End" : App_Hotkeys.LockInputs;
            return Check(InputLock, CheckState.Info, I18n.T("host.setup.checks.inputLock.title", new { key }),
                I18n.T("host.setup.checks.inputLock.detail", new { key }), I18n.T("host.setup.checks.inputLock.action"));
        }

        private static int Rank(CheckState state)
        {
            switch (state)
            {
                case CheckState.Blocking: return 0;
                case CheckState.Warning: return 1;
                case CheckState.Busy: return 2;
                case CheckState.Info: return 3;
                default: return 4;
            }
        }

        private static bool StartsWithDocuments(string? path) =>
            !string.IsNullOrWhiteSpace(path) && path.TrimStart('\\', '/').StartsWith("Documents", StringComparison.OrdinalIgnoreCase);

        private static readonly object CacheLock = new object();
        private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(5);
        private static DateTime overlaysCachedUntilUtc = DateTime.MinValue;
        private static List<string> cachedOverlays = new List<string>();
        private static DateTime steamRunningCachedUntilUtc = DateTime.MinValue;
        private static bool cachedSteamRunning;
        private static string? cachedSteamOwnedAppId;
        private static DateTime steamOwnedCachedUntilUtc = DateTime.MinValue;
        private static bool cachedSteamOwned;

        internal static void InvalidateCache()
        {
            lock (CacheLock)
            {
                overlaysCachedUntilUtc = DateTime.MinValue;
                steamRunningCachedUntilUtc = DateTime.MinValue;
                steamOwnedCachedUntilUtc = DateTime.MinValue;
            }
        }

        private static List<string> GetCachedOverlays()
        {
            DateTime now = DateTime.UtcNow;
            lock (CacheLock)
            {
                if (now < overlaysCachedUntilUtc)
                {
                    return cachedOverlays;
                }
            }

            List<string> fresh = EnvironmentChecker.DetectRunningOverlays();
            lock (CacheLock)
            {
                cachedOverlays = fresh;
                overlaysCachedUntilUtc = now.Add(CacheTtl);
            }
            return fresh;
        }

        private static bool GetCachedSteamRunning()
        {
            DateTime now = DateTime.UtcNow;
            lock (CacheLock)
            {
                if (now < steamRunningCachedUntilUtc)
                {
                    return cachedSteamRunning;
                }
            }

            bool fresh = Nucleus.Gaming.Tools.Steam.SteamBridgeManager.IsSteamRunning();
            lock (CacheLock)
            {
                cachedSteamRunning = fresh;
                steamRunningCachedUntilUtc = now.Add(CacheTtl);
            }
            return fresh;
        }

        private static bool GetCachedSteamOwned(string appId)
        {
            DateTime now = DateTime.UtcNow;
            lock (CacheLock)
            {
                if (now < steamOwnedCachedUntilUtc && string.Equals(cachedSteamOwnedAppId, appId, StringComparison.Ordinal))
                {
                    return cachedSteamOwned;
                }
            }

            bool fresh = Nucleus.Gaming.Tools.Steam.SteamBridgeManager.IsAppOwnedInLocalSteam(appId);
            lock (CacheLock)
            {
                cachedSteamOwnedAppId = appId;
                cachedSteamOwned = fresh;
                steamOwnedCachedUntilUtc = now.Add(CacheTtl);
            }
            return fresh;
        }

        private static SetupCheck Check(string id, CheckState state, string title, string? detail = null, string? action = null)
        {
            return new SetupCheck { Id = id, State = state, Title = title, Detail = detail, ActionLabel = action };
        }

        /// <summary>
        /// Starts Nucleus Co-op again as administrator (UAC prompt) and closes this instance, as CheckGameRequirements did.
        /// Returns false when the user refused the prompt.
        /// </summary>
        public static bool RestartAsAdministrator()
        {
            try
            {
                string exe = Assembly.GetEntryAssembly()?.Location ?? Process.GetCurrentProcess().MainModule.FileName;
                Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true, Verb = "runas" });
            }
            catch (Exception e)
            {
                ServiceLog.Info("setup: restart as administrator cancelled: " + e.Message);
                return false;
            }

            //The UAC prompt gave the new instance enough time; the single-instance check sees this one gone.
            Process.GetCurrentProcess().Kill();
            return true;
        }
    }
}
