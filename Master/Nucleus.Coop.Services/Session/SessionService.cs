using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Nucleus.Bridge;
using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services.Notices;
using Nucleus.Coop.Services.Lan;
using Nucleus.Coop.Services.Setup;
using Nucleus.Coop.Services.Startup;
using Nucleus.Gaming;
using Nucleus.Gaming.App.Settings;
using Nucleus.Gaming.Controls.SetupScreen;
using Nucleus.Gaming.Coop;
using Nucleus.Gaming.Coop.InputManagement;
using Nucleus.Gaming.Localization;
using Nucleus.Gaming.Tools.GlobalWindowMethods;

namespace Nucleus.Coop.Services.Session
{
    /// <summary>
    /// The play session on the bridge. Replaces Core_Interface.PlayClicked / I_GameHandlerEndFunc / Handler_Ended:
    /// launch through GameProfile.InitializeHandlerStartup (native launch dialogs stay), stop on a worker thread (End
    /// sleeps about 9 s), and after every end (stop, hotkey, games closed, launch error) a full reset of the setup,
    /// because the launch changed the setup objects. UI thread, except the documented callbacks.
    /// </summary>
    internal sealed class SessionService : ISessionService
    {
        private readonly SetupSession setup;
        private readonly IBridgeEvents events;
        private readonly IHostShell shell;
        private readonly NoticeBoard? notices;
        private readonly LanSessionService? lanSession;
        private readonly SessionLog log;
        private readonly Timer pollTimer;

        private SessionState? active;//Launching, Running or Ending while a session exists
        private IGameHandler? handler;
        private DateTime? startedAt;
        private string? lastError;
        private string? lastErrorDetails;
        private string? lastErrorHelpUrl;
        private Exception? lastException;
        private string? lastSignature;
        private int endedOnce;
        private int pollQueued;
        private bool starting;

        //What the summary of the session needs from the moment it started.
        private string sessionGameId = "";
        private string sessionGameName = "";
        private List<SessionSummaryPlayer> sessionPlayers = new List<SessionSummaryPlayer>();
        private bool reachedRunning;
        private SessionSummary? lastSession;
        private readonly SplitCalculatorCoordinator splitTest = new SplitCalculatorCoordinator();
        private readonly SessionMetricsTracker sessionMetrics = new SessionMetricsTracker();
        private readonly PerInstanceAudio instanceAudio = new PerInstanceAudio();
        private bool wasSplitTest;
        private bool stopRequestedByUser;
        private DateTime lastSplitTopMostUtc = DateTime.MinValue;
        private bool quickMenuOpen;
        private bool wasMaximizedBeforeQuickMenu;
        private bool hidWindowsForQuickMenu;

        public SessionService(SetupSession setup, IBridgeEvents events, IHostShell shell, NoticeBoard? notices = null, LanSessionService? lanSession = null)
        {
            this.setup = setup;
            this.events = events;
            this.shell = shell;
            this.notices = notices;
            this.lanSession = lanSession;
            log = new SessionLog(events);
            pollTimer = new Timer(_ => OnPoll(), null, Timeout.Infinite, Timeout.Infinite);

            setup.OpenChanged += () => EmitIfChanged(force: true);
            setup.AutoPlayRequested = AutoPlay;
            //Every message of the on-screen display (hotkeys, launch, profile code) during a session. Any thread.
            WPF_OSD.MessageShown += (duration, text) =>
            {
                if (active != null && !string.IsNullOrEmpty(text))
                {
                    events.Emit(new SessionNotice { Text = text, DurationMs = duration });
                }
            };
            Nucleus.Gaming.Coop.InputManagement.Gamepads.GamepadShortcuts.QuickMenuRequested += () =>
            {
                setup.Post(() =>
                {
                    if (active != null)
                    {
                        try { ToggleQuickMenu(); } catch { }
                    }
                });
            };
        }

        public SessionSnapshot Get() => Build();

        public List<SessionLogEntry> GetLog() => log.Entries();

        // ---------------------------------------------------------------- play

        public SessionSnapshot Play()
        {
            if (active != null || starting)
            {
                throw SetupSession.Conflict("sessionRunning", I18n.T("host.session.errors.alreadyRunning"));
            }

            setup.EnsureOpen();
            starting = true;
            try
            {
                SetupSnapshot snapshot = setup.CommitCommand();//pump once more: identities are fresh

                if (!snapshot.Flow.CanPlay)
                {
                    throw SetupSession.Conflict("cannotPlay", I18n.T("host.session.errors.notReady"));
                }

                if (lanSession != null && lanSession.GetActiveJoinConflicts(snapshot).Count > 0)
                {
                    throw SetupSession.Conflict("lanIdentityConflict", I18n.T("lanSession.conflicts.blockedError"));
                }

                if (Nucleus.Gaming.Tools.Steam.SteamBridgeManager.CliForceEnabled && !Nucleus.Gaming.Tools.Steam.SteamBridgeManager.IsSteamRunning())
                {
                    throw SetupSession.Conflict("steamNotRunning", I18n.T("host.setup.errors.steamNotRunning"));
                }

                lastError = null;
                lastErrorDetails = null;
                lastErrorHelpUrl = null;
                lastException = null;
                lastSession = null;
                stopRequestedByUser = false;
                sessionGameId = snapshot.GameId;
                sessionGameName = snapshot.GameName;
                sessionPlayers = SessionSummaryBuilder.Players(snapshot);
                reachedRunning = false;
                notices?.TakeLaunchFailure();//a stale report of an earlier launch
                log.Clear();
                log.Start();
                sessionMetrics.Start();
                instanceAudio.Clear();
                setup.SessionActive = true;
                active = SessionState.Launching;
                startedAt = DateTime.UtcNow;
                Interlocked.Exchange(ref endedOnce, 0);

                GenericGameHandler.LaunchMetadataLines = BuildLaunchMetadataLines(isSplitTest: false);

                try
                {
                    //Disposes the device timers, reloads the handler script, clones the setup (CleanClone) and starts the
                    //handler's threads; Ended is subscribed before the handler starts (R10).
                    GameProfile.InitializeHandlerStartup(OnHandlerEnded);
                    handler = GameProfile.I_GameHandler;
                }
                catch (Exception e)
                {
                    ServiceLog.Error($"session: launch failed\n{e.StackTrace}", e);
                    lastError = e.Message;
                    lastException = e;
                    Finish();
                    throw new BridgeException(BridgeErrorKind.Unavailable, I18n.T("host.session.errors.startFailed", new { error = e.Message }), new { reason = "launchFailed" });
                }

                lanSession?.OnSessionStarted(snapshot);
                pollTimer.Change(500, 500);
                EmitIfChanged(force: true);

                return Build();
            }
            finally
            {
                starting = false;
            }
        }

        public SessionSnapshot StartSplitTest(StartSplitTestRequest request)
        {
            if (active != null || starting)
            {
                throw SetupSession.Conflict("alreadyRunning", I18n.T("host.session.errors.alreadyRunning"));
            }

            if (request == null || string.IsNullOrWhiteSpace(request.GameId))
            {
                throw new BridgeException(BridgeErrorKind.InvalidRequest, "GameId is required.");
            }

            setup.EnsureOpen();
            starting = true;
            try
            {
                UserGameInfo? game = setup.Game;
                if (game == null || game.GameGuid != request.GameId || !File.Exists(game.ExePath ?? ""))
                {
                    throw SetupSession.Conflict("cannotPlay", I18n.T("host.session.errors.notReady"));
                }

                List<UserScreen>? screens = GameProfile.Instance?.Screens;
                if (screens == null || screens.Count == 0)
                {
                    throw SetupSession.Conflict("cannotPlay", I18n.T("host.session.errors.notReady"));
                }

                int screenIndex = request.ScreenIndex >= 0 && request.ScreenIndex < screens.Count ? request.ScreenIndex : 0;

                string? layoutRefusal = BoundsFunctions.SetLayout(screenIndex, SnapshotMath.ToScreenType(request.Layout));
                if (layoutRefusal != null)
                {
                    throw SetupSession.Conflict("cannotPlay", I18n.T("host.session.errors.notReady"));
                }

                UserScreen targetScreen = screens[screenIndex];
                List<KeyValuePair<Rectangle, RectangleF>> slots = targetScreen.SubScreensBounds.ToList();
                if (slots.Count == 0)
                {
                    throw SetupSession.Conflict("cannotPlay", I18n.T("host.session.errors.notReady"));
                }

                int targetCount = request.InstanceCount.HasValue && request.InstanceCount.Value > 0
                    ? Math.Min(request.InstanceCount.Value, slots.Count)
                    : slots.Count;

                List<PlayerInfo> selectedDevices = new List<PlayerInfo>();
                if (request.DeviceIds != null)
                {
                    foreach (string devId in request.DeviceIds)
                    {
                        PlayerInfo? found = SetupSnapshotBuilder.FindDevice(devId);
                        if (found != null && !selectedDevices.Contains(found))
                        {
                            selectedDevices.Add(found);
                        }
                    }
                }

                if (selectedDevices.Count == 0)
                {
                    PlayerInfo? fallback = GameProfile.AssignedDevices.FirstOrDefault()
                        ?? GameProfile.Instance.DevicesList.FirstOrDefault(d => !DeviceIds.IsVirtual(d.HIDDeviceID?.FirstOrDefault()))
                        ?? GameProfile.Instance.DevicesList.FirstOrDefault();
                    if (fallback != null)
                    {
                        selectedDevices.Add(fallback);
                    }
                }

                GameProfile.AssignedDevices.Clear();
                GameProfile.DevicesToMerge.Clear();
                GameProfile.Instance.DevicesList.Clear();

                for (int i = 0; i < targetCount; i++)
                {
                    KeyValuePair<Rectangle, RectangleF> slot = slots[i];
                    if (selectedDevices.Count == 0)
                    {
                        PlayerInfo fallbackClone = new PlayerInfo
                        {
                            PlayerID = i,
                            Nickname = $"SplitTest {i + 1}",
                            IsInputUsed = true,
                            ScreenIndex = screenIndex,
                            Owner = targetScreen,
                            MonitorBounds = slot.Key,
                            DefaultMonitorBounds = slot.Key,
                            EditBounds = slot.Value,
                            InputType = InputType.XInput,
                            IsController = true,
                            IsXInput = true,
                            GamepadId = 0,
                            HIDDeviceID = new[] { $"SplitTest_Pad_{i}" },
                        };
                        GameProfile.Instance.DevicesList.Add(fallbackClone);
                        GameProfile.AssignedDevices.Add(fallbackClone);
                        continue;
                    }

                    bool hasController = selectedDevices.Any(d => !d.IsRawKeyboard && !d.IsRawMouse && !d.IsKeyboardPlayer);
                    if (hasController)
                    {
                        PlayerInfo primarySrc = selectedDevices.First(d => !d.IsRawKeyboard && !d.IsRawMouse && !d.IsKeyboardPlayer);
                        PlayerInfo primary = CloneDeviceForSlot(primarySrc, i, screenIndex, targetScreen, slot);
                        foreach (PlayerInfo extra in selectedDevices.Where(d => d != primarySrc))
                        {
                            primary.InstanceGuests.Add(CloneDeviceForSlot(extra, i, screenIndex, targetScreen, slot));
                        }
                        GameProfile.Instance.DevicesList.Add(primary);
                        GameProfile.AssignedDevices.Add(primary);
                    }
                    else
                    {
                        // Only keyboard/mouse selected: add each so CleanClone merges raw keyboard + mouse on the same MonitorBounds.
                        foreach (PlayerInfo src in selectedDevices)
                        {
                            PlayerInfo clone = CloneDeviceForSlot(src, i, screenIndex, targetScreen, slot);
                            GameProfile.Instance.DevicesList.Add(clone);
                            GameProfile.AssignedDevices.Add(clone);
                        }
                    }
                }

                lastError = null;
                lastErrorDetails = null;
                lastErrorHelpUrl = null;
                lastException = null;
                lastSession = null;
                stopRequestedByUser = false;
                sessionGameId = game.GameGuid;
                sessionGameName = game.Game?.GameName ?? "";
                sessionPlayers = new List<SessionSummaryPlayer>();
                reachedRunning = false;
                notices?.TakeLaunchFailure();
                log.Clear();
                log.Start();
                sessionMetrics.Start();
                instanceAudio.Clear();
                setup.SessionActive = true;
                active = SessionState.Launching;
                startedAt = DateTime.UtcNow;
                Interlocked.Exchange(ref endedOnce, 0);

                wasSplitTest = true;
                splitTest.Begin(request.Layout, targetCount);
                GenericGameHandler.SplitTestActive = true;
                GenericGameHandler.SplitTestGate = splitTest.WaitForNextOrFinish;
                GenericGameHandler.SplitTestCompleted = splitTest.OnAllLaunched;
                GenericGameHandler.LaunchMetadataLines = BuildLaunchMetadataLines(isSplitTest: true, splitLayout: request.Layout, splitTargetSlots: targetCount);

                try
                {
                    GameProfile.InitializeHandlerStartup(OnHandlerEnded);
                    handler = GameProfile.I_GameHandler;
                }
                catch (Exception e)
                {
                    ServiceLog.Error($"session: split test launch failed\n{e.StackTrace}", e);
                    lastError = e.Message;
                    Finish();
                    throw new BridgeException(BridgeErrorKind.Unavailable, I18n.T("host.session.errors.startFailed", new { error = e.Message }), new { reason = "launchFailed" });
                }

                lastSplitTopMostUtc = DateTime.UtcNow;
                shell.SetTopMost(true);
                pollTimer.Change(500, 500);
                EmitIfChanged(force: true);
                return Build();
            }
            finally
            {
                starting = false;
            }
        }

        private static PlayerInfo CloneDeviceForSlot(
            PlayerInfo src,
            int playerIndex,
            int screenIndex,
            UserScreen targetScreen,
            KeyValuePair<Rectangle, RectangleF> slot)
        {
            return new PlayerInfo
            {
                PlayerID = playerIndex,
                Nickname = $"SplitTest {playerIndex + 1}",
                IsInputUsed = true,
                ScreenIndex = screenIndex,
                Owner = targetScreen,
                Display = src.Display,
                MonitorBounds = slot.Key,
                DefaultMonitorBounds = slot.Key,
                EditBounds = slot.Value,
                InputType = src.InputType,
                IsController = src.IsController,
                IsXInput = src.IsXInput,
                IsSDL2 = src.IsSDL2,
                IsSDL3 = src.IsSDL3,
                IsDInput = src.IsDInput,
                IsKeyboardPlayer = src.IsKeyboardPlayer,
                IsRawKeyboard = src.IsRawKeyboard,
                IsRawMouse = src.IsRawMouse,
                RawKeyboardDeviceHandle = src.RawKeyboardDeviceHandle,
                RawMouseDeviceHandle = src.RawMouseDeviceHandle,
                GamepadId = src.GamepadId,
                GamepadGuid = src.GamepadGuid,
                GamepadProductGuid = src.GamepadProductGuid,
                GamepadMask = src.GamepadMask,
                GamepadName = src.GamepadName,
                HIDDeviceID = src.HIDDeviceID,
                RawHID = src.RawHID,
                InstanceId = src.InstanceId,
                DeviceKey = src.DeviceKey,
            };
        }

        private static List<string> BuildLaunchMetadataLines(bool isSplitTest, ScreenLayout? splitLayout = null, int splitTargetSlots = 0)
        {
            List<string> lines = new List<string>();

            if (isSplitTest)
            {
                lines.Add($"-Launch mode: SplitCalculator (Layout: {splitLayout}, Target slots: {splitTargetSlots})");
            }
            else if (!string.IsNullOrWhiteSpace(GenericGameHandler.CliLaunchCommand))
            {
                lines.Add($"-Launch mode: CLI ({GenericGameHandler.CliLaunchCommand})");
                GenericGameHandler.CliLaunchCommand = null;
            }
            else
            {
                lines.Add("-Launch mode: Normal UI");
            }

            try
            {
                List<string> overlays = EnvironmentChecker.DetectRunningOverlays();
                lines.Add("-Active overlays: " + (overlays.Count == 0 ? "None" : string.Join(", ", overlays)));
            }
            catch
            {
            }

            bool customSaves = !string.IsNullOrWhiteSpace(App_Misc.CustomSavesFolder);
            lines.Add($"-Nucleus saves folder: {Globals.NucleusSavesRoot} ({(customSaves ? "custom" : "default")})");

            try
            {
                bool isAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
                lines.Add($"-Running as Administrator: {isAdmin}");
            }
            catch
            {
            }

            if (App_Misc.NucleusMultiInstances)
            {
                lines.Add("-Multi-Nucleus Instances Enabled");
            }

            if (!isSplitTest && Nucleus.Gaming.Tools.Steam.SteamBridgeManager.EnabledForSession && GameProfile.Game != null)
            {
                lines.Add($"-Steam Bridge Enabled (AppID: {GameProfile.Game.SteamID})");
            }

            if (GameProfile.Game != null)
            {
                var customMapping = Nucleus.Gaming.Coop.InputManagement.InputMappingStore.Load(GameProfile.Game.GUID);
                if (customMapping != null)
                {
                    lines.Add($"-Input mapping: {customMapping.Mode} ({Path.GetFileName(Nucleus.Gaming.Coop.InputManagement.InputMappingStore.GetFilePath(customMapping.GameGuid))})");
                }
            }

            if (!isSplitTest)
            {
                string profileInfo = GameProfile.Loaded
                    ? $"{(string.IsNullOrWhiteSpace(GameProfile.Title) ? $"#{GameProfile.CurrentProfileId}" : GameProfile.Title)} (saved profile)"
                    : "Manual setup";
                lines.Add($"-Profile: {profileInfo}");
            }

            // Log any unresolved initial environment checks (excluding antivirus).
            try
            {
                foreach (EnvironmentCheck check in EnvironmentChecker.RunNonAntivirusChecks(Globals.NucleusInstallRoot))
                {
                    if (check.Status != EnvironmentCheckStatus.Ok)
                    {
                        lines.Add($"-Environment check [{check.Status.ToString().ToUpperInvariant()}]: {check.Id} ({check.Title}) - {check.Detail}");
                    }
                }
            }
            catch
            {
            }

            return lines;
        }

        private static void LogShutdownSummary(GenericGameHandler? generic, bool userStopped, DateTime startedUtc)
        {
            TimeSpan duration = DateTime.UtcNow - startedUtc;
            string reason = userStopped ? "User stopped (Stop / Hotkey)" : "Handler or game instances exited";
            string header = $"[SHUTDOWN] Reason: {reason} | Duration: {duration:hh\\:mm\\:ss}";
            DebugLogFile.Write("HANDLER", header);
            GenericGameHandler.LogHook?.Invoke(header);

            List<PlayerInfo>? players = generic?.profile?.DevicesList;
            if (players == null || players.Count == 0)
            {
                return;
            }

            for (int i = 0; i < players.Count; i++)
            {
                try
                {
                    PlayerInfo p = players[i];
                    Process? proc = p.ProcessData?.Process;
                    int pid = proc?.Id ?? p.ProcessID;
                    if (proc != null && proc.HasExited)
                    {
                        int code = proc.ExitCode;
                        string codeStr = code < 0 || code > 0xFFFF ? $"{code} (0x{unchecked((uint)code):X8})" : code.ToString();
                        string line = $"[SHUTDOWN] Instance {i + 1} (PID {pid}): Exited with code {codeStr}";
                        DebugLogFile.Write("HANDLER", line);
                        GenericGameHandler.LogHook?.Invoke(line);
                    }
                    else if (pid > 0)
                    {
                        string line = $"[SHUTDOWN] Instance {i + 1} (PID {pid}): Active at shutdown";
                        DebugLogFile.Write("HANDLER", line);
                        GenericGameHandler.LogHook?.Invoke(line);
                    }
                }
                catch
                {
                }
            }
        }

        private static void CleanupSplitTestProfiles()
        {
            HashSet<string> roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string? root in new[] { Globals.NucleusSavesRoot, Globals.NucleusDocumentsSavesRoot, Globals.DefaultSavesRoot })
            {
                if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
                {
                    roots.Add(root!);
                }
            }

            foreach (string root in roots)
            {
                try
                {
                    foreach (string dir in Directory.GetDirectories(root, "SplitTest *"))
                    {
                        try
                        {
                            Directory.Delete(dir, recursive: true);
                        }
                        catch (Exception ex)
                        {
                            ServiceLog.Warn($"session: failed to delete SplitTest profile folder {dir}", ex);
                        }
                    }
                }
                catch (Exception ex)
                {
                    ServiceLog.Warn($"session: failed to enumerate SplitTest profile folders in {root}", ex);
                }
            }
        }

        public SessionSnapshot ContinueSplitTest()
        {
            if (active == null || !splitTest.IsActive)
            {
                throw SetupSession.Conflict("noSession", I18n.T("host.session.errors.notRunning"));
            }

            splitTest.Continue();
            EmitIfChanged(force: true);
            return Build();
        }

        public SessionSnapshot FinishSplitTest()
        {
            if (active == null || !splitTest.IsActive)
            {
                throw SetupSession.Conflict("noSession", I18n.T("host.session.errors.notRunning"));
            }

            splitTest.Finish();
            EmitIfChanged(force: true);
            return Build();
        }

        private void AutoPlay()
        {
            if (active != null || starting)
            {
                return;
            }

            try
            {
                Play();
            }
            catch (BridgeException e)
            {
                ServiceLog.Info("session: profile auto play not started: " + e.Message);
            }
        }

        // ---------------------------------------------------------------- stop

        public SessionSnapshot Stop()
        {
            if (active == null || handler == null)
            {
                throw SetupSession.Conflict("noSession", I18n.T("host.session.errors.notRunning"));
            }

            if (active == SessionState.Ending)
            {
                return Build();
            }

            //End returns at once while inputs are locked (and the session goes on).
            if (LockInputRuntime.IsLocked)
            {
                throw SetupSession.Conflict("inputsLocked", I18n.T("host.session.errors.inputsLocked", new { key = App_Hotkeys.LockInputs }));
            }

            IGameHandler stopping = handler;
            SessionState previous = active.Value;
            stopRequestedByUser = true;
            active = SessionState.Ending;
            EmitIfChanged(force: true);

            Task.Run(() =>
            {
                try
                {
                    stopping.End(true);
                }
                catch (Exception e)
                {
                    ServiceLog.Error("session: End failed", e);
                }

                setup.Post(() =>
                {
                    //End returned early (inputs locked in the meantime): the session goes on.
                    if (!stopping.HasEnded && active == SessionState.Ending && handler == stopping)
                    {
                        active = previous;
                        lastError = I18n.T("host.session.errors.stopLocked");
                        EmitIfChanged(force: true);
                    }
                });
            });

            return Build();
        }

        /// <summary>Handler Ended event: raised on the thread that ended the session (worker, hotkey, update tick).</summary>
        private void OnHandlerEnded()
        {
            lanSession?.OnSessionEnded();
            if (Interlocked.Exchange(ref endedOnce, 1) == 0)
            {
                setup.Post(Finish);
            }
        }

        /// <summary>UI thread: the session is over (or failed to start). Always resets the setup.</summary>
        private void Finish()
        {
            pollTimer.Change(Timeout.Infinite, Timeout.Infinite);
            instanceAudio.Clear();
            Nucleus.Gaming.Tools.Steam.SteamBridgeManager.StopSession(null);
            Nucleus.Gaming.Tools.Steam.SteamBridgeManager.CliForceEnabled = false;

            if (handler is GenericGameHandler generic && !string.IsNullOrEmpty(generic.error))
            {
                lastError = generic.error;
            }

            //The crash report of a failed launch (LogManager.LogExceptionFile), shown with the error.
            string? report = notices?.TakeLaunchFailure();
            if (report != null)
            {
                lastErrorDetails = report;
                lastError ??= I18n.T("host.session.errors.launchFailed");
            }

            lastErrorHelpUrl = lastError != null ? ResolveErrorHelpUrl(lastException, lastError, lastErrorDetails) : null;
            lastException = null;

            lastSession = SessionSummaryBuilder.Build(
                sessionGameId,
                sessionGameName,
                startedAt ?? DateTime.UtcNow,
                DateTime.UtcNow,
                reachedRunning,
                sessionPlayers,
                lastError,
                log.Entries());

            GameProfile.I_GameHandler = null;
            LogShutdownSummary(handler as GenericGameHandler, stopRequestedByUser, startedAt ?? DateTime.UtcNow);
            handler = null;
            active = null;
            setup.SessionActive = false;
            bool cleanupSplitProfiles = wasSplitTest;
            wasSplitTest = false;
            stopRequestedByUser = false;
            splitTest.Abort();
            GenericGameHandler.SplitTestActive = false;
            GenericGameHandler.SplitTestGate = null;
            GenericGameHandler.SplitTestCompleted = null;
            GenericGameHandler.LaunchMetadataLines = null;
            foreach (string metricLine in sessionMetrics.StopAndFormatLines())
            {
                DebugLogFile.Write("HANDLER", metricLine);
                GenericGameHandler.LogHook?.Invoke(metricLine);
            }

            log.Stop();

            if (cleanupSplitProfiles)
            {
                CleanupSplitTestProfiles();
            }

            try
            {
                setup.ResetAfterSession();
            }
            catch (Exception e)
            {
                ServiceLog.Error("session: setup reset failed", e);
            }

            quickMenuOpen = false;
            hidWindowsForQuickMenu = false;
            shell.SetTopMost(false);
            shell.RestoreWindow();
            setup.ProfilesChanged();//the launch may have saved a profile
            EmitIfChanged(force: true);
        }

        private void OnPoll()
        {
            if (Interlocked.Exchange(ref pollQueued, 1) == 0)
            {
                setup.Post(() =>
                {
                    Interlocked.Exchange(ref pollQueued, 0);

                    if (active == null)
                    {
                        return;
                    }

                    try { sessionMetrics.Tick(); } catch { }
                    try { instanceAudio.SyncPending(); } catch { }

                    //All windows set up (SaveGameProfile ran at the end of Play): the session runs.
                    if (active == SessionState.Launching && (GameProfile.Saved || splitTest.IsFinished))
                    {
                        active = SessionState.Running;
                        reachedRunning = true;
                    }

                    //The handler ended without raising Ended (it failed before starting its threads).
                    if (handler != null && handler.HasEnded && Volatile.Read(ref endedOnce) == 0)
                    {
                        OnHandlerEnded();
                    }

                    if (splitTest.IsActive && (DateTime.UtcNow - lastSplitTopMostUtc).TotalSeconds >= 10)
                    {
                        lastSplitTopMostUtc = DateTime.UtcNow;
                        shell.SetTopMost(true);
                    }

                    EmitIfChanged(force: splitTest.IsActive);
                });
            }
        }

        public SessionSnapshot ToggleQuickMenu()
        {
            if (active == null || GenericGameHandler.Instance == null || GenericGameHandler.Instance.HasEnded)
            {
                quickMenuOpen = false;
                return Build();
            }

            if (!quickMenuOpen)
            {
                wasMaximizedBeforeQuickMenu = shell.IsMaximized;
                quickMenuOpen = true;

                // Maximize Nucleus behind the games first so when the game windows drop, Nucleus is already in place.
                shell.SetMaximized(true);

                // Drop game windows out of topmost idempotently so they do not fight Nucleus for focus.
                hidWindowsForQuickMenu = false;
                Thread dropThread = new Thread(() =>
                {
                    try
                    {
                        bool didHide = GlobalWindowMethods.HideGameWindows(bypassInputLock: true);
                        if (didHide)
                        {
                            hidWindowsForQuickMenu = true;
                        }
                    }
                    catch (Exception e)
                    {
                        ServiceLog.Warn("session: HideGameWindows failed while opening Quick Menu", e);
                    }

                    setup.Post(() =>
                    {
                        if (quickMenuOpen && active != null)
                        {
                            shell.SetTopMost(true);
                            shell.RestoreWindow();
                        }
                    });
                })
                {
                    IsBackground = true,
                    Name = "Nucleus.QuickMenu.Open",
                };
                dropThread.SetApartmentState(ApartmentState.STA);
                dropThread.Start();
            }
            else
            {
                quickMenuOpen = false;
                bool restoreGames = hidWindowsForQuickMenu;
                hidWindowsForQuickMenu = false;

                shell.SetTopMost(false);
                shell.SetMaximized(wasMaximizedBeforeQuickMenu);

                if (restoreGames)
                {
                    Thread restoreThread = new Thread(() =>
                    {
                        try
                        {
                            GlobalWindowMethods.ShowGameWindows(bypassInputLock: true);
                            GlobalWindowMethods.ChangeForegroundWindow();
                        }
                        catch (Exception e)
                        {
                            ServiceLog.Warn("session: restoring game windows failed while closing Quick Menu", e);
                        }
                    })
                    {
                        IsBackground = true,
                        Name = "Nucleus.QuickMenu.Close",
                    };
                    restoreThread.SetApartmentState(ApartmentState.STA);
                    restoreThread.Start();
                }
            }

            EmitIfChanged(force: true);
            return Build();
        }

        // ---------------------------------------------------------------- actions

        public SessionSnapshot RunAction(SessionActionRequest request)
        {
            if (active == null || GenericGameHandler.Instance == null || GenericGameHandler.Instance.HasEnded)
            {
                throw SetupSession.Conflict("noSession", I18n.T("host.session.errors.notRunning"));
            }

            SessionActionInfo info = Actions().First(a => a.Action == request.Action);

            if (!info.Available)
            {
                throw SetupSession.Conflict("notAvailable", I18n.T("host.session.errors.actionUnavailable", new { action = info.Label }));
            }

            //As HotkeyListener: cutscenes mode and toggling input lock pass through locked inputs.
            if (LockInputRuntime.IsLocked && request.Action != SessionAction.CutscenesMode && request.Action != SessionAction.ToggleLockInputs)
            {
                throw SetupSession.Conflict("inputsLocked", I18n.T("host.session.errors.inputsLocked", new { key = App_Hotkeys.LockInputs }));
            }

            Action action = HotkeyFunction(request.Action);
            // Unlocking inputs keeps Quick Menu open so the user can stop/adjust; locking inputs returns straight to the game.
            bool keepQuickMenu = request.Action == SessionAction.ToggleLockInputs && LockInputRuntime.IsLocked;
            bool restoreFromQuickMenu = quickMenuOpen && !keepQuickMenu;
            bool unhideBeforeAction = false;

            if (restoreFromQuickMenu)
            {
                quickMenuOpen = false;
                unhideBeforeAction = hidWindowsForQuickMenu;
                hidWindowsForQuickMenu = false;
                shell.SetTopMost(false);
                shell.SetMaximized(wasMaximizedBeforeQuickMenu);
                EmitIfChanged(force: true);
            }

            //The hotkeys run on the hotkey listener's STA thread: these functions wait and touch other windows, keep them off the UI thread.
            Thread thread = new Thread(() =>
            {
                try
                {
                    if (unhideBeforeAction)
                    {
                        GlobalWindowMethods.ShowHideWindows();
                        if (request.Action == SessionAction.ToggleTopmost)
                        {
                            // Closing Quick Menu already restored the game windows back on top.
                            return;
                        }
                        Thread.Sleep(150);
                    }

                    action();
                    if (request.Action == SessionAction.ToggleLockInputs)
                    {
                        setup.Post(() => EmitIfChanged(force: true));
                    }
                }
                catch (Exception e)
                {
                    ServiceLog.Warn($"session: action {request.Action} failed", e);
                }
            })
            {
                IsBackground = true,
                Name = "Nucleus session action",
            };

            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();

            return Build();
        }

        // ---------------------------------------------------------------- per-instance audio (Mute / Volume / Output per PID)

        public InstanceAudioState GetInstanceAudio(InstanceAudioRequest request)
        {
            (PlayerInfo player, int pid, string? initialOutput) = RequireRunningInstance(request?.PlayerNumber ?? 0);
            return instanceAudio.Read(request!.PlayerNumber, pid, setup.Audio, initialOutput);
        }

        public InstanceAudioState SetInstanceAudio(SetInstanceAudioRequest request)
        {
            if (request == null)
            {
                throw new BridgeException(BridgeErrorKind.InvalidParams, "request is required.");
            }

            (PlayerInfo player, int pid, string? initialOutput) = RequireRunningInstance(request.PlayerNumber);
            InstanceAudioState state = instanceAudio.Apply(
                request.PlayerNumber,
                pid,
                setup.Audio,
                request.Muted,
                request.Volume,
                request.OutputDeviceId,
                initialOutput);
            EmitIfChanged(force: true);
            return state;
        }

        private (PlayerInfo player, int pid, string? initialOutput) RequireRunningInstance(int playerNumber)
        {
            if (active == null || active == SessionState.Ending || !(handler is GenericGameHandler generic) || generic.HasEnded)
            {
                throw SetupSession.Conflict("noSession", I18n.T("host.session.errors.notRunning"));
            }

            List<PlayerInfo>? players = generic.profile?.DevicesList;
            int index = playerNumber - 1;
            if (players == null || index < 0 || index >= players.Count)
            {
                throw new BridgeException(BridgeErrorKind.NotFound, I18n.T("host.session.errors.unknownPlayer"), new { reason = "unknownPlayer" });
            }

            PlayerInfo player = players[index];
            InstanceStage stage = StageOf(player, out int? pid, out _);
            if (!pid.HasValue || pid.Value <= 0 || stage == InstanceStage.Exited)
            {
                throw SetupSession.Conflict("notReady", I18n.T("host.session.errors.notRunning"));
            }

            string? initialOutput = null;
            if (GameProfile.AudioInstances != null && GameProfile.AudioInstances.TryGetValue($"AudioInstance{playerNumber}", out string? configured) && !string.IsNullOrWhiteSpace(configured))
            {
                initialOutput = configured;
            }

            return (player, pid.Value, initialOutput);
        }

        // ---------------------------------------------------------------- instance restart (Nucleus 2.5)

        public async Task<SessionSnapshot> RestartInstance(RestartInstanceRequest request)
        {
            if (active == null || active == SessionState.Ending || !(handler is GenericGameHandler generic) || generic.HasEnded)
            {
                throw InstanceRestart.Refusal("noSession");
            }

            List<PlayerInfo>? players = generic.profile?.DevicesList;
            int index = (request?.PlayerNumber ?? 0) - 1;

            if (players == null || index < 0 || index >= players.Count)
            {
                throw InstanceRestart.Refusal("unknownPlayer");
            }

            int playerId = players[index].PlayerID;

            //A game that still runs is closed first, which waits for it (up to 10 s): off the UI thread.
            (bool started, string? reason) = await Task.Run(() =>
            {
                bool ok = GlobalWindowMethods.RequestInstanceRestart(playerId, out string refusal);
                return (ok, refusal);
            });

            if (!started)
            {
                ServiceLog.Info($"session: restart of player {index + 1} refused ({reason})");
                throw InstanceRestart.Refusal(reason);
            }

            ServiceLog.Info($"session: restart of player {index + 1} requested");
            EmitIfChanged(force: true);
            return Build();
        }

        private static string? RestartRefusal(SessionState? state, GenericGameHandler? generic)
        {
            GenericGameInfo? gen = generic?.CurrentGameInfo;

            if (gen == null || generic!.HasEnded)
            {
                return "noSession";
            }

            return InstanceRestart.RefusalNow(
                state == SessionState.Running || state == SessionState.Launching,
                GameProfile.Saved,
                GlobalWindowMethods.RestartThreadIsRunning,
                gen.ProcessChangesAtEnd,
                gen.CantRestartInstances,
                gen.GameReLaunchByItself);
        }

        /// <summary>The function each hotkey calls (HotkeyListener.WndProc).</summary>
        private static Action HotkeyFunction(SessionAction action)
        {
            switch (action)
            {
                case SessionAction.ToggleTopmost:
                    return GlobalWindowMethods.ShowHideWindows;
                case SessionAction.SetFocus:
                    return () =>
                    {
                        GlobalWindowMethods.ChangeForegroundWindow();
                        Globals.MainOSD?.Show(2000, I18n.T("engine.osd.windowsUnfocused"));
                    };
                case SessionAction.ResetWindows:
                    return () => GlobalWindowMethods.ResetingWindows = true;
                case SessionAction.CutscenesMode:
                    return GlobalWindowMethods.ToggleCutScenesMode;
                case SessionAction.SwitchLayout:
                    return GlobalWindowMethods.SwitchLayout;
                case SessionAction.ToggleShortcutsReminder:
                    return () =>
                    {
                        foreach (var reminder in GenericGameHandler.Instance?.shortcutsReminders.ToList() ?? new List<Nucleus.Coop.Forms.ShortcutsReminder>())
                        {
                            reminder.Toggle(7);
                        }
                    };
                case SessionAction.ToggleLockInputs:
                    return () =>
                    {
                        GenericGameHandler? inst = GenericGameHandler.Instance;
                        if (inst == null) return;
                        if (!LockInputRuntime.IsLocked)
                        {
                            Globals.MainOSD?.Show(1000, I18n.T("engine.osd.inputsLocked"));
                            LockInputRuntime.Lock(
                                inst.CurrentGameInfo?.LockInputSuspendsExplorer ?? true,
                                inst.CurrentGameInfo?.ProtoInput.FreezeExternalInputWhenInputNotLocked ?? true,
                                inst.CurrentGameInfo?.ProtoInput);
                            if (inst.CurrentGameInfo?.ToggleUnfocusOnInputsLock == true)
                            {
                                GlobalWindowMethods.ChangeForegroundWindow();
                            }
                        }
                        else
                        {
                            LockInputRuntime.Unlock(
                                inst.CurrentGameInfo?.ProtoInput.FreezeExternalInputWhenInputNotLocked ?? true,
                                inst.CurrentGameInfo?.ProtoInput);
                            Globals.MainOSD?.Show(1000, I18n.T("engine.osd.inputsUnlocked"));
                        }
                    };
                default:
                    return () => WindowsMerger.Instance?.SwitchChildFocus();
            }
        }

        private static string? Hotkey(string[]? keys)
        {
            if (keys == null || keys.Length < 2 || string.IsNullOrEmpty(keys[1]))
            {
                return null;
            }

            return string.IsNullOrEmpty(keys[0]) || keys[0] == "None" ? keys[1] : $"{keys[0]}+{keys[1]}";
        }

        private List<SessionActionInfo> Actions()
        {
            GenericGameHandler? instance = GenericGameHandler.Instance;
            bool running = active != null && active != SessionState.Ending && instance != null && !instance.HasEnded;
            bool ready = running && GameProfile.Saved;//layout and cutscenes need the windows set up

            SessionActionInfo Info(SessionAction action, string label, string[]? keys, bool available) =>
                new SessionActionInfo { Action = action, Label = label, Hotkey = Hotkey(keys), Available = available };

            return new List<SessionActionInfo>
            {
                Info(SessionAction.ToggleTopmost, I18n.T("host.session.actions.toggleTopmost"), App_Hotkeys.TopMost, running),
                Info(SessionAction.SetFocus, I18n.T("host.session.actions.setFocus"), App_Hotkeys.SetFocus, running),
                Info(SessionAction.ResetWindows, I18n.T("host.session.actions.resetWindows"), App_Hotkeys.ResetWindows, running),
                Info(SessionAction.CutscenesMode, I18n.T("host.session.actions.cutscenesMode"), App_Hotkeys.CutscenesMode, ready),
                Info(SessionAction.SwitchLayout, I18n.T("host.session.actions.switchLayout"), App_Hotkeys.SwitchLayout, ready),
                Info(SessionAction.ToggleShortcutsReminder, I18n.T("host.session.actions.shortcutsReminder"), App_Hotkeys.ShortcutsReminder, running && instance!.shortcutsReminders.Count > 0),
                Info(SessionAction.SwitchMergerForeground, I18n.T("host.session.actions.switchMergerForeground"), App_Hotkeys.SwitchMergerForeGroundChild, running && WindowsMerger.Instance != null),
                new SessionActionInfo
                {
                    Action = SessionAction.ToggleLockInputs,
                    Label = I18n.T("session.controls.lockKey"),
                    Hotkey = string.IsNullOrEmpty(App_Hotkeys.LockInputs) ? "End" : App_Hotkeys.LockInputs,
                    Available = ready,
                },
            };
        }

        // ---------------------------------------------------------------- snapshot

        private SessionSnapshot Build()
        {
            UserGameInfo? game = setup.Game ?? (active != null ? GameProfile.GameInfo : null);

            SessionSnapshot snapshot = new SessionSnapshot
            {
                State = active ?? (setup.IsOpen ? SessionState.Setup : SessionState.Idle),
                GameId = game?.GameGuid,
                GameName = game?.Game?.GameName,
                StartedAt = active != null ? startedAt : null,
                InputsLocked = LockInputRuntime.IsLocked,
                Error = lastError,
                ErrorDetails = lastError != null ? lastErrorDetails : null,
                ErrorHelpUrl = lastError != null ? lastErrorHelpUrl : null,
                Actions = Actions(),
                StopHotkey = Hotkey(App_Hotkeys.StopSession),
                LockInputsKey = string.IsNullOrEmpty(App_Hotkeys.LockInputs) ? "End" : App_Hotkeys.LockInputs,
                LastSession = lastSession,
                Telemetry = active != null ? sessionMetrics.GetLatestTelemetry() : null,
                QuickMenuOpen = active != null && quickMenuOpen,
            };

            if (active != null && handler is GenericGameHandler generic)
            {
                snapshot.Instances = Instances(generic);
                snapshot.RestartRefusal = RestartRefusal(active, generic);
            }

            if (splitTest.IsActive)
            {
                snapshot.SplitTest = splitTest.BuildSnapshot();
            }

            return snapshot;
        }

        /// <summary>
        /// The launch players (the cloned profile's list), with a stage derived from their runtime fields: Waiting before
        /// a process exists, Starting until the window is placed (ProcessData.Setted), Ready after, Exited when the process
        /// ended (Crashed when with an error), Restarting while Nucleus starts it again. Approximate: the launch doesn't
        /// report its progress per instance.
        /// </summary>
        private List<SessionInstance> Instances(GenericGameHandler generic)
        {
            List<SessionInstance> instances = new List<SessionInstance>();
            List<PlayerInfo>? players = generic.profile?.DevicesList;
            int restartingId = GlobalWindowMethods.RestartingPlayerId;

            for (int i = 0; players != null && i < players.Count; i++)
            {
                PlayerInfo player;

                try
                {
                    player = players[i];
                }
                catch (ArgumentOutOfRangeException)
                {
                    break;//the launch thread changed the list
                }

                bool restarting = restartingId >= 0 && player.PlayerID == restartingId;
                InstanceStage stage = InstanceRestart.Stage(StageOf(player, out int? processId, out bool exitedWithError), restarting);

                PerInstanceAudio.TrackedAudio? audio = null;
                if (processId.HasValue && processId.Value > 0)
                {
                    string? initialOutput = null;
                    if (GameProfile.AudioInstances != null && GameProfile.AudioInstances.TryGetValue($"AudioInstance{i + 1}", out string? configured) && !string.IsNullOrWhiteSpace(configured))
                    {
                        initialOutput = configured;
                    }
                    audio = instanceAudio.GetCached(processId.Value, initialOutput);
                }

                SessionInstance instance = new SessionInstance
                {
                    PlayerNumber = i + 1,
                    Nickname = string.IsNullOrEmpty(player.Nickname) ? null : player.Nickname,
                    ScreenIndex = player.ScreenIndex,
                    Bounds = SnapshotMath.ToRect(player.MonitorBounds),
                    Stage = stage,
                    ProcessId = processId,
                    Crashed = InstanceRestart.Crashed(stage, exitedWithError),
                    RestartFailed = !restarting && player.PlayerID >= 0 && GlobalWindowMethods.RestartGaveUp(player.PlayerID),
                    AudioMuted = audio?.Muted ?? false,
                    AudioVolume = audio?.Volume ?? 100,
                    AudioOutputId = audio?.OutputDeviceId ?? AudioOutputs.Default,
                };

                instance.Devices.Add(DeviceIds.KindOf(player.InputType));//KBM after CleanClone: KeyboardMouse

                foreach (PlayerInfo guest in player.InstanceGuests.ToList())
                {
                    instance.Devices.Add(DeviceIds.KindOf(guest.InputType));
                }

                instances.Add(instance);
            }

            return instances;
        }

        private static InstanceStage StageOf(PlayerInfo player, out int? processId, out bool exitedWithError)
        {
            processId = null;
            exitedWithError = false;
            ProcessData? data = player.ProcessData;
            Process? process = data?.Process;

            try
            {
                if (process != null)
                {
                    processId = process.Id;

                    if (process.HasExited)
                    {
                        exitedWithError = GlobalWindowMethods.ExitedWithError(process);
                        return InstanceStage.Exited;
                    }
                }
                else if (player.ProcessID != 0)
                {
                    processId = player.ProcessID;
                }
            }
            catch (Exception)
            {
                return InstanceStage.Exited;
            }

            if (data == null && processId == null)
            {
                return InstanceStage.Waiting;
            }

            return data != null && (data.Setted || data.Finished) ? InstanceStage.Ready : InstanceStage.Starting;
        }

        private const string MissingFileFaqUrl = "https://www.splitscreen.me/docs/faq/#25--why-is-nucleus-co-op-showing-an-error-message-that-it-can-not-find-a-file-when-launching-a-handler";
        private const string HandlerLaunchFaqUrl = "https://www.splitscreen.me/docs/faq/#19--a-nucleus-co-op-handler-doesnt-launchis-not-working-why";

        internal static string ResolveErrorHelpUrl(Exception? ex, string? error, string? details)
        {
            for (Exception? cur = ex; cur != null; cur = cur.InnerException)
            {
                if (cur is FileNotFoundException || cur is DirectoryNotFoundException)
                {
                    return MissingFileFaqUrl;
                }
            }

            string combined = $"{error}\n{details}";
            if (combined.IndexOf("FileNotFoundException", StringComparison.OrdinalIgnoreCase) >= 0 ||
                combined.IndexOf("DirectoryNotFoundException", StringComparison.OrdinalIgnoreCase) >= 0 ||
                combined.IndexOf("Could not find file", StringComparison.OrdinalIgnoreCase) >= 0 ||
                combined.IndexOf("Could not find a part of the path", StringComparison.OrdinalIgnoreCase) >= 0 ||
                combined.IndexOf("cannot find the file", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return MissingFileFaqUrl;
            }

            return HandlerLaunchFaqUrl;
        }

        private void EmitIfChanged(bool force)
        {
            SessionSnapshot snapshot = Build();
            string signature = JsonConvert.SerializeObject(snapshot);

            if (force || signature != lastSignature)
            {
                lastSignature = signature;
                events.Emit(new SessionChanged { Snapshot = snapshot });
            }
        }
    }
}
