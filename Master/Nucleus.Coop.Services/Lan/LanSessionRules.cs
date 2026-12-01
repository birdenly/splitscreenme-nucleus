using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Nucleus.Bridge.Contracts;
using Nucleus.Gaming;
using Nucleus.Gaming.Coop;
using Nucleus.Gaming.Coop.Generic;

namespace Nucleus.Coop.Services.Lan
{
    /// <summary>Pure, deterministic rules shared by the UI and CLI LAN checks.</summary>
    internal static class LanSessionRules
    {
        public static List<string> IdentityKeys(SetupSnapshot snapshot)
        {
            IEnumerable<string?> raw = snapshot.Players
                .SelectMany(p => new[]
                {
                    Canonical("name", p.Nickname),
                    Canonical("steam", p.SteamId),
                })
                .Where(value => value != null);

            return raw.Select(value => Hash(value!)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static List<string> PlayerNicknames(SetupSnapshot snapshot) =>
            snapshot.Players
                .Select((p, idx) => string.IsNullOrWhiteSpace(p.Nickname) ? $"Player{(p.Number > 0 ? p.Number : idx + 1)}" : p.Nickname.Trim())
                .ToList();

        public static List<LanIdentityConflict> FindConflicts(LanSessionInfo remote, SetupSnapshot? localSnapshot)
        {
            List<LanIdentityConflict> list = new List<LanIdentityConflict>();
            if (localSnapshot == null || remote?.IdentityKeys == null || remote.IdentityKeys.Count == 0)
            {
                return list;
            }

            HashSet<string> remoteKeys = new HashSet<string>(remote.IdentityKeys, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < localSnapshot.Players.Count; i++)
            {
                SetupPlayer player = localSnapshot.Players[i];
                string? nameCanon = Canonical("name", player.Nickname);
                string? steamCanon = Canonical("steam", player.SteamId);
                bool nameConflict = nameCanon != null && remoteKeys.Contains(Hash(nameCanon));
                bool steamConflict = steamCanon != null && remoteKeys.Contains(Hash(steamCanon));
                if (nameConflict || steamConflict)
                {
                    list.Add(new LanIdentityConflict
                    {
                        PlayerNumber = player.Number > 0 ? player.Number : i + 1,
                        Nickname = player.Nickname ?? "",
                        SteamId = player.SteamId ?? "",
                        NicknameConflict = nameConflict,
                        SteamIdConflict = steamConflict,
                    });
                }
            }

            return list;
        }

        public static LanCheckResult Check(LanSessionInfo remote, GenericGameInfo? local, IEnumerable<string> localIdentityKeys, string localNucleusVersion, SetupSnapshot? localSnapshot = null)
        {
            bool installed = local != null;
            int? localHandlerVersion = installed && local!.Hub.Handler.Version >= 0 ? local.Hub.Handler.Version : (int?)null;
            bool? handlerMatch = installed && localHandlerVersion.HasValue && remote.HandlerVersion.HasValue
                ? localHandlerVersion.Value == remote.HandlerVersion.Value
                : (bool?)null;
            List<LanIdentityConflict> conflicts = FindConflicts(remote, localSnapshot);
            int overlapCount = remote.IdentityKeys
                .Intersect(localIdentityKeys ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase)
                .Count();

            return new LanCheckResult
            {
                HandlerInstalled = installed,
                LocalHandlerVersion = localHandlerVersion,
                HandlerVersionMatch = handlerMatch,
                NucleusVersionMatch = !string.IsNullOrWhiteSpace(remote.NucleusVersion) &&
                                      string.Equals(remote.NucleusVersion, localNucleusVersion, StringComparison.OrdinalIgnoreCase),
                LocalNucleusVersion = localNucleusVersion,
                IdentityConflict = overlapCount > 0 || conflicts.Count > 0,
                ConflictingIdentityCount = Math.Max(overlapCount, conflicts.Count),
                Conflicts = conflicts,
                CanContinue = installed,
            };
        }

        private static string? Canonical(string kind, string? value)
        {
            string normalized = value?.Trim() ?? "";
            return normalized.Length == 0 ? null : kind + ":" + normalized.ToUpperInvariant();
        }

        private static string Hash(string value)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "").ToLowerInvariant();
            }
        }
    }
}
