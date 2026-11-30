using Microsoft.Win32;
using Nucleus.Coop.Host;
using Nucleus.Gaming;
using Nucleus.Gaming.App.Settings;
using Nucleus.Gaming.Cache;
using Nucleus.Gaming.Localization;
using Nucleus.Gaming.Windows;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Nucleus.Coop
{
    static class Program
    {      
        // Read by name through reflection (Nucleus.Coop.Services Setup/SetupChecks.cs): do not rename.
        public static bool ForcedBadPath;

        [STAThread]
        static void Main(string[] args)
        {
            // Settings.ini and the logs are resolved from the working directory (Globals.ini): make it the install folder.
            string installFolder = InstallPaths.Root;
            if (!string.Equals(Environment.CurrentDirectory.TrimEnd('\\'), installFolder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                Environment.CurrentDirectory = installFolder;
            }

            try
            {
                AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
                Application.ThreadException += Application_ThreadException;

                RunApplication(args);
            }
            catch (Exception ex)
            {
                LogFatalError(ex);
                ShowFatalError(ex);
            }
        }

        static void ShowFatalError(Exception ex)
        {
            string title;
            string message;

            try
            {
                title = I18n.T("engine.host.fatalError.title");
                message = I18n.T("engine.host.fatalError.message", new { message = ex.Message, stackTrace = ex.StackTrace });
            }
            catch
            {
                //The strings themselves may be what failed: the message must still show.
                title = "Fatal Error";
                message = $"A fatal error occurred:\n{ex.Message} {ex.StackTrace}";
            }

            MessageBox.Show(message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        static void RunApplication(string[] args)
        {
            // initialize DPIManager BEFORE setting 
            // the application to be DPI aware
            DPIManager.PreInitialize();
            User32Util.SetProcessDpiAwareness(ProcessDPIAwareness.ProcessDpiUnaware);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // HostStartup.GameId keeps args[0] (game GUID); --legacy-ui is still accepted (old shortcuts) and ignored.
            HostStartup.Parse(args);
            RegisterCliInstallation();
            SetInteractiveTaskbarIdentity();

            // Strings before any message, start checks included: i18n\<language>.json, the saved language (Settings.ini
            // [Misc] AppLanguage) or the one matching Windows until the user picks one.
            I18n.Initialize();

            if (StartChecks.IsInvalidDriveFormat())
            {
                return;
            }

            App_Settings_Loader.InitializeSettings();
            PlayersIdentityCache.LoadPlayersIdentityCache();

            if (!App_Misc.NucleusMultiInstances)
            {
                if (StartChecks.IsAlreadyRunning())
                    return;
            }

            StartChecks.Check_VCRVersion();
            StartChecks.CheckWebView2Runtime();

            if (!App_Misc.DisablePathCheck)
            {
                if (!StartChecks.StartCheck(true))
                    ForcedBadPath = true;
            }

            StartChecks.CheckFilesIntegrity();
            StartChecks.CheckUserEnvironment();
            if (!HostStartup.IsCliLaunch)
            {
                StartChecks.CheckAppUpdate();
            }
            StartChecks.CheckDebugLogSize();
            StartChecks.CleanLogs();

            HostApplication.Run();
        }

        private static void RegisterCliInstallation()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\SplitScreenMe\NucleusCoop"))
                {
                    if (key == null)
                    {
                        return;
                    }

                    key.SetValue("ExecutablePath", Application.ExecutablePath, RegistryValueKind.String);
                    key.SetValue("Version", Globals.Version ?? string.Empty, RegistryValueKind.String);
                }
            }
            catch
            {
                // Best-effort registration for external CLI callers; never block app startup.
            }
        }

        private static void SetInteractiveTaskbarIdentity()
        {
            // Profile/preset shortcuts keep the shell identity from their .lnk so Windows
            // can use the game's icon. A normal Nucleus window gets its own taskbar group.
            if (HostStartup.IsAutoLaunch)
            {
                return;
            }

            try
            {
                SetCurrentProcessExplicitAppUserModelID("Splitscreen.Me.NucleusCoop");
            }
            catch
            {
                // Keep startup working if this shell API is unavailable.
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

        static void LogFatalError(Exception ex)
        {
            File.AppendAllText("crashlog.txt", $"[{DateTime.Now}] {ex}\n");
        }

        static void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            var ex = e.ExceptionObject as Exception;
            if (ex != null)
            {
                LogFatalError(ex);
            }
        }

        static void Application_ThreadException(object sender, System.Threading.ThreadExceptionEventArgs e)
        {
            LogFatalError(e.Exception);
        }
    }
}
