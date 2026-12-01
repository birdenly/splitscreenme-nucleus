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

        public static LanCheckResult Check(LanSessionInfo remote, GenericGameInfo? local, IEnumerable<string> localIdentityKeys, string localNucleusVersion)
        {
            bool installed = local != null;
            int? localHandlerVersion = installed && local!.Hub.Handler.Version >= 0 ? local.Hub.Handler.Version : (int?)null;
            bool? handlerMatch = installed && localHandlerVersion.HasValue && remote.HandlerVersion.HasValue
                ? localHandlerVersion.Value == remote.HandlerVersion.Value
                : (bool?)null;
            int conflicts = remote.IdentityKeys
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
                IdentityConflict = conflicts > 0,
                ConflictingIdentityCount = conflicts,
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
