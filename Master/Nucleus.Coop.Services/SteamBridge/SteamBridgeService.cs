using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Nucleus.Bridge;
using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services.Setup;
using Nucleus.Gaming;
using Nucleus.Gaming.App.Settings;
using Nucleus.Gaming.Coop;
using Nucleus.Gaming.Localization;
using Nucleus.Gaming.Tools.Steam;

namespace Nucleus.Coop.Services.SteamBridge
{
    /// <summary>
    /// Manages global Steam Bridge state, eligible library games (with offline Steam ownership checks),
    /// and achievement viewing/syncing for the Steam Bridge sidebar tab.
    /// </summary>
    internal sealed class SteamBridgeService : ISteamBridgeService
    {
        public SteamBridgeState Get()
        {
            bool steamRunning = SteamBridgeManager.IsSteamRunning();
            List<SteamBridgeGame> games = new List<SteamBridgeGame>();

            GameManager? manager = GameManager.Instance;
            if (manager?.User?.Games != null)
            {
                foreach (UserGameInfo userGame in manager.User.Games)
                {
                    GenericGameInfo? gen = userGame?.Game;
                    if (gen == null || !SteamBridgeManager.HasValidSteamAppId(gen))
                    {
                        continue;
                    }

                    string appId = gen.SteamID.Trim();
                    bool owned = SteamBridgeManager.IsAppOwnedInLocalSteam(appId);
                    var (_, achievements) = SteamBridgeManager.ReadAchievementsForApp(appId);

                    games.Add(new SteamBridgeGame
                    {
                        GameId = userGame!.GameGuid ?? "",
                        GameName = gen.GameName ?? userGame.GameGuid ?? "",
                        SteamAppId = appId,
                        OwnedInSteam = owned,
                        AchievementCount = achievements.Count,
                        UnlockedCount = achievements.Count(a => a.Unlocked),
                    });
                }
            }

            games.Sort((a, b) => string.Compare(a.GameName, b.GameName, StringComparison.OrdinalIgnoreCase));

            return new SteamBridgeState
            {
                Enabled = App_Misc.SteamBridge,
                SteamRunning = steamRunning,
                Games = games,
            };
        }

        public SteamBridgeState SetEnabled(SetEnabledRequest request)
        {
            if (request.Enabled && !SteamBridgeManager.IsSteamRunning())
            {
                throw SetupSession.Conflict("steamNotRunning", I18n.T("host.setup.errors.steamNotRunning"));
            }

            App_Misc.SteamBridge = request.Enabled;
            return Get();
        }

        public SteamBridgeAchievementsResult GetAchievements(GameRequest request)
        {
            UserGameInfo userGame = FindEligibleGame(request.GameId);
            GenericGameInfo gen = userGame.Game;
            string appId = gen.SteamID.Trim();
            bool owned = SteamBridgeManager.IsAppOwnedInLocalSteam(appId);
            var (hasSchema, items) = SteamBridgeManager.ReadAchievementsForApp(appId);

            return new SteamBridgeAchievementsResult
            {
                GameId = userGame.GameGuid ?? "",
                GameName = gen.GameName ?? "",
                SteamAppId = appId,
                OwnedInSteam = owned,
                HasSchema = hasSchema,
                Achievements = items.Select(a => new SteamBridgeAchievement
                {
                    Id = a.Id,
                    Name = a.Name,
                    Unlocked = a.Unlocked,
                }).ToList(),
            };
        }

        public SteamBridgeAchievementsResult SyncAchievements(GameRequest request)
        {
            UserGameInfo userGame = FindEligibleGame(request.GameId);
            GenericGameInfo gen = userGame.Game;

            if (!SteamBridgeManager.IsSteamRunning())
            {
                throw SetupSession.Conflict("steamNotRunning", I18n.T("host.setup.errors.steamNotRunning"));
            }

            string exeDir = !string.IsNullOrEmpty(userGame.ExePath) ? Path.GetDirectoryName(userGame.ExePath) ?? "" : "";
            string rootFolder = exeDir;
            if (!string.IsNullOrEmpty(exeDir) && !string.IsNullOrEmpty(gen.BinariesFolder))
            {
                rootFolder = StringUtil.GetRootFromBinariesFolder(exeDir, gen.BinariesFolder);
            }

            if (!SteamBridgeManager.SyncAchievementsFromSteam(gen, rootFolder, out string error))
            {
                throw SetupSession.Conflict("syncFailed", error ?? "Failed to sync achievements from Steam.");
            }

            return GetAchievements(request);
        }

        private static UserGameInfo FindEligibleGame(string gameId)
        {
            GameManager? manager = GameManager.Instance;
            UserGameInfo? game = manager?.User?.Games?.FirstOrDefault(g =>
                string.Equals(g.GameGuid, gameId, StringComparison.OrdinalIgnoreCase) && g.Game != null);

            if (game == null)
            {
                throw new BridgeException(BridgeErrorKind.NotFound, I18n.T("host.errors.gameNotFound"), new { gameId });
            }

            if (!SteamBridgeManager.HasValidSteamAppId(game.Game))
            {
                throw SetupSession.Conflict("steamBridgeUnavailable", I18n.T("host.setup.errors.steamBridgeUnavailable"));
            }

            return game;
        }
    }
}
