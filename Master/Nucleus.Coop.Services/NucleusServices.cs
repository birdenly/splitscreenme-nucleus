using System;
using System.Threading;
using System.Threading.Tasks;
using Nucleus.Bridge;

namespace Nucleus.Coop.Services
{
    /// <summary>The app services exposed to in-process hosts (e.g. CLI launch).</summary>
    public sealed class NucleusServiceSet
    {
        public Bridge.Contracts.ILibraryService Library { get; internal set; } = null!;
        public Bridge.Contracts.IHandlersService Handlers { get; internal set; } = null!;
        public Bridge.Contracts.ISettingsService Settings { get; internal set; } = null!;
        public Bridge.Contracts.ISetupService Setup { get; internal set; } = null!;
        public Bridge.Contracts.IProfilesService Profiles { get; internal set; } = null!;
        public Bridge.Contracts.ISessionService Session { get; internal set; } = null!;
        public Bridge.Contracts.ILanSessionService LanSession { get; internal set; } = null!;
        public Bridge.Contracts.ISavesService Saves { get; internal set; } = null!;
        public Bridge.Contracts.ISteamBridgeService SteamBridge { get; internal set; } = null!;
    }

    /// <summary>Registers the app services on the bridge. Called once by the host's composition root, on the UI thread.</summary>
    public static class NucleusServices
    {
        /// <summary>Registers library, handlers, settings, setup, profiles and session services.</summary>
        /// <param name="bridge">Bridge to register the services on.</param>
        /// <param name="shell">Host window.</param>
        /// <param name="onReady">Optional callback invoked on the UI thread once the services are ready.</param>
        /// <param name="suppressAutoPlay">When true (CLI auto-launch), the caller owns starting the session instead of profile AutoPlay.</param>
        public static void Register(BridgeHost bridge, IHostShell shell, Action<NucleusServiceSet>? onReady = null, bool suppressAutoPlay = false)
        {
            // Languages first: the page needs its strings before the library has loaded.
            bridge.Register<Bridge.Contracts.II18nService>(new Localization.I18nService(bridge.Events));

            // Out-of-game engine messages (handler errors at startup included) go to the web UI from now on.
            var notices = new Notices.NoticeBoard(bridge.Events);
            Nucleus.Gaming.Forms.UserPrompts.Handler = new Notices.WebUserPrompts(notices, () => shell.PageState, Nucleus.Gaming.Forms.UserPrompts.Native);
            Nucleus.Gaming.CleanGameContent.LockedFolderHandler = (gameId, path) =>
            {
                var processes = Library.LockedFolderUnlocker.FindLockingProcesses(path);
                bridge.Events.Emit(new Bridge.Contracts.LockedFolderDetected
                {
                    GameId = gameId,
                    Path = path,
                    Processes = processes,
                });
            };
            bridge.Register<Bridge.Contracts.INoticesService>(notices);

            // The supporters credits need neither the library nor the handlers.
            bridge.Register<Bridge.Contracts.ISupportersService>(new Supporters.SupportersService());

            // Library, handlers, settings, setup, profiles and session all use GameManager (every handler + the
            // library). It loads in the background while the window and the page start; the services are created on
            // the UI thread once it is ready, and calls made meanwhile wait for them without blocking the UI thread.
            var ui = new Startup.UiDispatcher(shell.UiContext);
            Task<NucleusServiceSet> services = Startup.NucleusCore.StartAsync(ui, bridge.Events)
                .ContinueWith(t => ui.InvokeAsync(() =>
                {
                    NucleusServiceSet set = CreateServices(t.GetAwaiter().GetResult(), bridge, shell, notices, suppressAutoPlay);
                    onReady?.Invoke(set);
                    return set;
                }),
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default)
                .Unwrap();

            bridge.RegisterDeferred(Select<Bridge.Contracts.ILibraryService>(services, s => s.Library));
            bridge.RegisterDeferred(Select<Bridge.Contracts.IHandlersService>(services, s => s.Handlers));
            bridge.RegisterDeferred(Select<Bridge.Contracts.ISettingsService>(services, s => s.Settings));
            bridge.RegisterDeferred(Select<Bridge.Contracts.ISetupService>(services, s => s.Setup));
            bridge.RegisterDeferred(Select<Bridge.Contracts.IProfilesService>(services, s => s.Profiles));
            bridge.RegisterDeferred(Select<Bridge.Contracts.ISessionService>(services, s => s.Session));
            bridge.RegisterDeferred(Select<Bridge.Contracts.ILanSessionService>(services, s => s.LanSession));
            bridge.RegisterDeferred(Select<Bridge.Contracts.ISavesService>(services, s => s.Saves));
            bridge.RegisterDeferred(Select<Bridge.Contracts.ISteamBridgeService>(services, s => s.SteamBridge));
        }

        private static Task<T> Select<T>(Task<NucleusServiceSet> services, Func<NucleusServiceSet, T> pick) =>
            services.ContinueWith(t => pick(t.GetAwaiter().GetResult()), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        private static NucleusServiceSet CreateServices(Startup.NucleusCore core, BridgeHost bridge, IHostShell shell, Notices.NoticeBoard notices, bool suppressAutoPlay)
        {
            var handlersService = new Handlers.HandlersService(core);
            Handlers.IHandlerUpdater handlerUpdater = handlersService; // for the setup's "handler up to date" check before a launch

            // Setup, profiles and session: one shared headless setup state (device timers post to the UI thread).
            var setupSession = new Setup.SetupSession(bridge.Events, shell)
            {
                HandlerUpdater = handlerUpdater,
                SuppressAutoPlay = suppressAutoPlay,
            };
            var lanSession = new Lan.LanSessionService(bridge.Events, setupSession);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => lanSession.Dispose();

            return new NucleusServiceSet
            {
                Library = new Library.LibraryService(core),
                Handlers = handlersService,
                Settings = new Settings.SettingsService(core),
                Setup = new Setup.SetupService(setupSession),
                Profiles = new Profiles.ProfilesService(setupSession),
                Session = new Session.SessionService(setupSession, bridge.Events, shell, notices, lanSession),
                LanSession = lanSession,
                Saves = new Saves.SavesService(),
                SteamBridge = new SteamBridge.SteamBridgeService(),
            };
        }
    }
}
