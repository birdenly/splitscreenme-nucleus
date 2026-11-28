using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Nucleus.Gaming.Util
{
    /// <summary>
    /// Default partial mutex patterns used by <c>Game.DefaultMutexKilling</c> to close common
    /// single-instance mutexes (engine, generic mutex names, and normalized/fuzzy game names)
    /// without requiring explicit <c>Game.KillMutex</c> entries.
    /// </summary>
    public static class DefaultMutexes
    {
        private const double FuzzyThreshold = 0.82;
        private const int MinFuzzyLength = 6;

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
            "input",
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
            AddIfValid(patterns, NormalizeAlnum(exeBase));

            if (!string.IsNullOrWhiteSpace(gameName))
            {
                string trimmed = gameName.Trim();
                AddIfValid(patterns, trimmed);
                AddIfValid(patterns, NormalizeAlnum(trimmed));
            }

            return patterns
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        /// <summary>
        /// Checks whether a kernel object path's leaf mutex name matches any pattern
        /// (case-insensitive substring, normalized alphanumeric, or high-confidence fuzzy),
        /// skipping known SDK/Windows mutexes and per-process PID-scoped mutexes.
        /// </summary>
        public static bool MatchesAny(string objectName, IEnumerable<string> patterns, int processId = 0)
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

            if (ContainsPid(leafName, processId))
            {
                return false;
            }

            string normalizedLeaf = NormalizeAlnum(leafName);

            foreach (string pattern in patterns)
            {
                if (string.IsNullOrWhiteSpace(pattern))
                {
                    continue;
                }

                if (leafName.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }

                string normalizedPattern = NormalizeAlnum(pattern);
                if (normalizedPattern.Length >= 4 && normalizedLeaf.Length >= 4)
                {
                    if (normalizedLeaf.IndexOf(normalizedPattern, StringComparison.Ordinal) >= 0)
                    {
                        return true;
                    }

                    if (normalizedPattern.Length >= MinFuzzyLength &&
                        normalizedLeaf.Length >= MinFuzzyLength &&
                        !IsGenericKeyword(normalizedPattern) &&
                        Similarity(normalizedLeaf, normalizedPattern) >= FuzzyThreshold)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Normalizes a name to lowercase ASCII letters and digits only.
        /// </summary>
        public static string NormalizeAlnum(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            return new string(value
                .Where(char.IsLetterOrDigit)
                .Select(c => char.ToLowerInvariant(c))
                .ToArray());
        }

        private static bool IsGenericKeyword(string normalizedPattern)
        {
            foreach (string basePattern in BasePatterns)
            {
                if (string.Equals(normalizedPattern, NormalizeAlnum(basePattern), StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsPid(string name, int pid)
        {
            if (pid < 100)
            {
                return false;
            }

            string needle = pid.ToString(CultureInfo.InvariantCulture);
            int start = 0;
            while (start < name.Length)
            {
                int pos = name.IndexOf(needle, start, StringComparison.Ordinal);
                if (pos < 0)
                {
                    return false;
                }

                int end = pos + needle.Length;
                bool beforeOk = pos == 0 || !char.IsLetterOrDigit(name[pos - 1]);
                bool afterOk = end == name.Length || !char.IsLetterOrDigit(name[end]);
                if (beforeOk && afterOk)
                {
                    return true;
                }

                start = pos + 1;
            }

            return false;
        }

        private static double Similarity(string a, string b)
        {
            int maxLen = Math.Max(a.Length, b.Length);
            if (maxLen == 0)
            {
                return 1.0;
            }

            int dist = Levenshtein(a, b);
            return 1.0 - (double)dist / maxLen;
        }

        private static int Levenshtein(string a, string b)
        {
            int[,] dp = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) dp[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) dp[0, j] = j;

            for (int i = 1; i <= a.Length; i++)
            {
                for (int j = 1; j <= b.Length; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    dp[i, j] = Math.Min(
                        Math.Min(dp[i - 1, j] + 1, dp[i, j - 1] + 1),
                        dp[i - 1, j - 1] + cost);
                }
            }

            return dp[a.Length, b.Length];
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
