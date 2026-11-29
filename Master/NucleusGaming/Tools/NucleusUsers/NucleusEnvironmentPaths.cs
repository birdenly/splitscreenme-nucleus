using System;
using System.Collections;
using System.IO;

namespace Nucleus.Gaming.Tools.NucleusUsers
{
    /// <summary>
    /// Folders of the per-player Nucleus environment (<c>Game.UseNucleusEnvironment</c>): every player gets
    /// <c>&lt;user profile&gt;\NucleusCoop\&lt;nickname&gt;</c> as USERPROFILE, with its own AppData and, since Nucleus 2.5,
    /// its own temporary folder (TEMP and TMP), so instances no longer share <c>AppData\Local\Temp</c>.
    /// </summary>
    public static class NucleusEnvironmentPaths
    {
        /// <summary>The player's USERPROFILE under the active <see cref="Globals.NucleusSavesRoot"/>.</summary>
        public static string ActivePlayerProfile(string nickname)
        {
            return Path.Combine(Globals.NucleusSavesRoot, nickname);
        }

        /// <summary>The player's LOCALAPPDATA under the active <see cref="Globals.NucleusSavesRoot"/>.</summary>
        public static string ActivePlayerLocalAppData(string nickname)
        {
            return Path.Combine(ActivePlayerProfile(nickname), "AppData", "Local");
        }

        /// <summary>The player's TEMP and TMP under the active <see cref="Globals.NucleusSavesRoot"/>.</summary>
        public static string ActivePlayerTemp(string nickname)
        {
            return Path.Combine(ActivePlayerLocalAppData(nickname), "Temp");
        }

        /// <summary>The player's Documents folder under the active <see cref="Globals.NucleusDocumentsSavesRoot"/>.</summary>
        public static string ActivePlayerDocuments(string nickname)
        {
            return Path.Combine(Globals.NucleusDocumentsSavesRoot, nickname, "Documents");
        }

        /// <summary>Splits a full profile path (e.g. <c>D:\NucleusSaves\Player1</c>) into <c>HOMEDRIVE</c> and <c>HOMEPATH</c>.</summary>
        public static (string Drive, string HomePath) SplitHomeDriveAndPath(string profilePath)
        {
            string full = Path.GetFullPath(profilePath);
            string root = Path.GetPathRoot(full) ?? string.Empty;
            if (root.Length >= 2 && root[1] == ':')
            {
                string drive = root.Substring(0, 2);
                string rest = full.Substring(2);
                if (!rest.StartsWith("\\", StringComparison.Ordinal))
                {
                    rest = "\\" + rest;
                }
                return (drive, rest);
            }

            return (Environment.GetEnvironmentVariable("HOMEDRIVE") ?? "C:", full);
        }

        /// <summary>Sets HOMEDRIVE and HOMEPATH to match <paramref name="profilePath"/>.</summary>
        public static void SetHomeDriveAndPath(IDictionary environment, string profilePath)
        {
            if (environment == null)
            {
                throw new ArgumentNullException(nameof(environment));
            }

            (string drive, string path) = SplitHomeDriveAndPath(profilePath);
            environment["HOMEDRIVE"] = drive;
            environment["HOMEPATH"] = path;
        }

        /// <summary>Sets HOMEDRIVE and HOMEPATH to match <paramref name="profilePath"/>.</summary>
        public static void SetHomeDriveAndPath(System.Collections.Specialized.StringDictionary environment, string profilePath)
        {
            if (environment == null)
            {
                throw new ArgumentNullException(nameof(environment));
            }

            (string drive, string path) = SplitHomeDriveAndPath(profilePath);
            environment["HOMEDRIVE"] = drive;
            environment["HOMEPATH"] = path;
        }

        /// <summary><c>&lt;userEnvironmentRoot&gt;\NucleusCoop\&lt;nickname&gt;</c>: the player's USERPROFILE.</summary>
        public static string PlayerProfile(string userEnvironmentRoot, string nickname)
        {
            return $@"{userEnvironmentRoot}\NucleusCoop\{nickname}";
        }

        /// <summary>The player's LOCALAPPDATA: <c>&lt;player profile&gt;\AppData\Local</c>.</summary>
        public static string PlayerLocalAppData(string userEnvironmentRoot, string nickname)
        {
            return PlayerProfile(userEnvironmentRoot, nickname) + @"\AppData\Local";
        }

        /// <summary>The player's TEMP and TMP: <c>&lt;player profile&gt;\AppData\Local\Temp</c>.</summary>
        public static string PlayerTemp(string userEnvironmentRoot, string nickname)
        {
            return PlayerLocalAppData(userEnvironmentRoot, nickname) + @"\Temp";
        }

        /// <summary>
        /// TEMP and TMP for a process started without the Nucleus environment as another Windows user (Nucleus accounts):
        /// <c>&lt;LOCALAPPDATA&gt;\Temp</c> of that user, so it does not inherit the temporary folder of the user running Nucleus.
        /// </summary>
        public static string UserTemp(string localAppData)
        {
            return Path.Combine(localAppData, "Temp");
        }

        /// <summary>Sets TEMP and TMP to <paramref name="tempFolder"/> in an environment block (StringDictionary, Hashtable…).</summary>
        public static void SetTemp(IDictionary environment, string tempFolder)
        {
            if (environment == null)
            {
                throw new ArgumentNullException(nameof(environment));
            }

            environment["TEMP"] = tempFolder;
            environment["TMP"] = tempFolder;
        }

        /// <summary>Sets TEMP and TMP to <paramref name="tempFolder"/> in a <see cref="System.Diagnostics.ProcessStartInfo"/> environment.</summary>
        public static void SetTemp(System.Collections.Specialized.StringDictionary environment, string tempFolder)
        {
            if (environment == null)
            {
                throw new ArgumentNullException(nameof(environment));
            }

            environment["TEMP"] = tempFolder;
            environment["TMP"] = tempFolder;
        }
    }
}
