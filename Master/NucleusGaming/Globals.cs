using Nucleus.Gaming.App.Settings;
using Nucleus.Gaming.Controls;
using System;
using System.IO;

namespace Nucleus.Gaming
{
    public static class Globals
    {
        public const string Version = "3.0.0-beta-7";

        public static readonly IniFile ini = new IniFile(Path.Combine(Directory.GetCurrentDirectory(), "Settings.ini"));

        public static string GameProfilesFolder => Path.Combine(InstallPaths.Root, $"game profiles");
       
        public static readonly int NucleusMaxPlayers = 32;

        /// <summary>Folder of NucleusCoop.exe, in every process (see <see cref="InstallPaths.Root"/>).</summary>
        public static string NucleusInstallRoot => InstallPaths.Root;

        //Used so any launcher can add its own "main window" handle without worring about catching the window manually.
        public static IntPtr MainWindowHandle;

        public static string UserEnvironmentRoot => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        public static string UserDocumentsRoot = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        public static bool IsOneDriveEnabled = UserDocumentsRoot.Contains("OneDrive");

        /// <summary>Default Nucleus saves/environment root (<c>%USERPROFILE%\NucleusCoop</c>).</summary>
        public static string DefaultSavesRoot => Path.Combine(UserEnvironmentRoot, "NucleusCoop");

        /// <summary>True when the user has configured a custom saves/environment folder in <c>Settings.ini</c>.</summary>
        public static bool HasCustomSavesFolder => !string.IsNullOrWhiteSpace(App_Misc.CustomSavesFolder);

        /// <summary>
        /// Active root folder for per-player NucleusCoop saves, AppData, Documents, backups, and metadata.
        /// Uses <see cref="App_Misc.CustomSavesFolder"/> when configured, otherwise <see cref="DefaultSavesRoot"/>.
        /// </summary>
        public static string NucleusSavesRoot =>
            HasCustomSavesFolder
                ? App_Misc.CustomSavesFolder.TrimEnd('\\', '/')
                : DefaultSavesRoot;

        /// <summary>
        /// Active root folder for per-player Documents redirection. Matches <see cref="NucleusSavesRoot"/> when a custom
        /// saves folder is configured, or the legacy <c>&lt;parent of Documents&gt;\NucleusCoop</c> path by default.
        /// </summary>
        public static string NucleusDocumentsSavesRoot =>
            HasCustomSavesFolder
                ? NucleusSavesRoot
                : Path.Combine(Path.GetDirectoryName(UserDocumentsRoot) ?? UserEnvironmentRoot, "NucleusCoop");

        public static WPF_OSD MainOSD;
    }
}
