using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Nucleus.Gaming.Util
{
    /// <summary>
    /// Default partial mutex patterns used by <c>Game.DefaultMutexKilling</c> to close common
    /// single-instance mutexes (engine, generic mutex names, and game/executable names) without
    /// requiring explicit <c>Game.KillMutex</c> entries.
    /// </summary>
    public static class DefaultMutexes
    {
        private static readonly string[] BasePatterns =
        {
            "unrealengine",
            "unity",
            "crytek",
            "hl2_singleton",
            "valveplatform",
            "singleinstance",
            "singleton",
            "instance",
            "alreadyrunning",
            "isrunning",
            "running_mutex",
            "mutex"
        };

        private static readonly string[] ProtectedPrefixes =
        {
            "steam",
            "galaxy",
            "gog",
            "eos",
            "epic",
            "playfab",
            "msctf",
            "gameinput",
            "gamebar",
            "xbox",
            "xgame",
            "dbwinmutex",
            "shimcachemutex",
            "zoneslockedcachecountermutex",
            "raspbfile"
        };

        /// <summary>
        /// Builds the deduplicated list of case-insensitive partial mutex patterns for a game.
        /// </summary>
        public static string[] BuildPatterns(string gameName, string executableName)
        {
            var patterns = new List<string>(BasePatterns);

            string exeBase = string.IsNullOrWhiteSpace(executableName)
                ? null
                : Path.GetFileNameWithoutExtension(executableName.Trim());
            AddIfValid(patterns, exeBase);

            if (!string.IsNullOrWhiteSpace(gameName))
            {
                string trimmed = gameName.Trim();
                AddIfValid(patterns, trimmed);

                string compact = new string(trimmed.Where(char.IsLetterOrDigit).ToArray());
                AddIfValid(patterns, compact);
            }

            return patterns
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        /// <summary>
        /// Checks whether a kernel object path's leaf mutex name matches any pattern
        /// (case-insensitive), skipping known Windows system mutexes.
        /// </summary>
        public static bool MatchesAny(string objectName, IEnumerable<string> patterns)
        {
            if (string.IsNullOrWhiteSpace(objectName) || patterns == null)
            {
                return false;
            }

            int lastSlash = objectName.LastIndexOf('\\');
            string leafName = lastSlash >= 0 ? objectName.Substring(lastSlash + 1) : objectName;
            if (string.IsNullOrWhiteSpace(leafName))
            {
                return false;
            }

            foreach (string prefix in ProtectedPrefixes)
            {
                if (leafName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            foreach (string pattern in patterns)
            {
                if (!string.IsNullOrWhiteSpace(pattern) &&
                    leafName.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static void AddIfValid(List<string> patterns, string candidate)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && candidate.Length >= 3)
            {
                patterns.Add(candidate);
            }
        }
    }
}
