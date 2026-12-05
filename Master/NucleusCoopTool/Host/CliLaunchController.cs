using Nucleus.Bridge;
using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services;
using Nucleus.Coop.Services.Setup;
using Nucleus.Gaming.Coop;
using System;
using System.Collections.Generic;
using System.Linq;
using Threading = System.Threading;
using System.Windows.Forms;

namespace Nucleus.Coop.Host
{
    /// <summary>
    /// Coordinates headless CLI / desktop-shortcut launches on top of the v3 services:
    /// opens the game, loads the requested profile or applies a CLI preset, starts the session,
    /// and closes Nucleus once the session ends.
    /// </summary>
    internal sealed class CliLaunchController : IDisposable
    {
        private readonly HostForm form;
        private CliLaunchPrompt prompt;
        private Timer profileWaitTimer;
        private Timer pollTimer;
        private Timer cleanupCloseTimer;
        private NucleusServiceSet services;
        private bool cancelled;
        private bool launchStarted;
        private bool handlerStarted;
        private bool closing;
        private SessionState? lastObservedState;

        public CliLaunchController(HostForm form)
        {
            this.form = form;
        }

        public void Start()
        {
            if (!HostStartup.IsAutoLaunch)
            {
                return;
            }

            prompt = new CliLaunchPrompt();
            prompt.CancelRequested += OnPromptCancelRequested;
            prompt.Show();
            prompt.Refresh();
        }

        public void OnServicesReady(NucleusServiceSet serviceSet)
        {
            if (!HostStartup.IsAutoLaunch || cancelled || closing || launchStarted)
            {
                return;
            }

            launchStarted = true;
            services = serviceSet;

            try
            {
                RunLaunchFlow();
            }
            catch (BridgeException ex)
            {
                Abort(ex.Message);
            }
            catch (Exception ex)
            {
                HostLog.Error("CLI launch failed.", ex);
                Abort(ex.Message);
            }
        }

        private void RunLaunchFlow()
        {
            LanSessionInfo selectedLanSession = ResolveLanSession();
            if (!string.IsNullOrWhiteSpace(HostStartup.LanCheckGameId) && selectedLanSession == null)
            {
                return;
            }
            string gameId = ResolveGameId();
            if (gameId == null)
            {
                Abort($"The game \"{HostStartup.GameId}\" was not found in your Nucleus library.");
                return;
            }

            SetupSnapshot snap = services.Setup.Open(new GameRequest { GameId = gameId });
            prompt?.SetGameName(snap.GameName);

            if (HostStartup.SteamBridge)
            {
                if (!Nucleus.Gaming.Tools.Steam.SteamBridgeManager.IsSteamRunning())
                {
                    Abort("Steam must be open to launch with --steam-bridge.");
                    return;
                }

                Nucleus.Gaming.Tools.Steam.SteamBridgeManager.CliForceEnabled = true;
            }

            if (selectedLanSession != null)
            {
                LanCheckResult check = services.LanSession.Check(new LanCheckRequest { Session = selectedLanSession });
                if (!check.HandlerInstalled)
                {
                    Abort($"The handler for {selectedLanSession.GameName} is not installed on this PC.");
                    return;
                }

                if (check.HandlerVersionMatch == false || !check.NucleusVersionMatch)
                {
                    HostLog.Warning($"CLI LAN check: version mismatch (handlerMatch={check.HandlerVersionMatch}, nucleusMatch={check.NucleusVersionMatch}); continuing.");
                }

                if (check.IdentityConflict)
                {
                    HostLog.Warning($"CLI LAN check: {check.ConflictingIdentityCount} identity fingerprint(s) overlap; continuing with the requested handler setup.");
                }

                services.LanSession.StartJoin(new LanCheckRequest { Session = selectedLanSession });
            }

            if (HostStartup.ProfileId > 0 || !string.IsNullOrWhiteSpace(HostStartup.ProfileTitle))
            {
                LaunchWithProfile(snap);
            }
            else
            {
                LaunchWithPreset(snap);
                StartSessionMonitor();
            }
        }

        private LanSessionInfo ResolveLanSession()
        {
            if (string.IsNullOrWhiteSpace(HostStartup.LanCheckGameId))
            {
                return null;
            }

            prompt?.SetStatus("Searching for LAN sessions...");
            LanDiscoverySnapshot snapshot = services.LanSession.Discover(Threading.CancellationToken.None).GetAwaiter().GetResult();
            List<LanSessionInfo> matches = snapshot.Sessions
                .Where(s => string.Equals(s.GameId, HostStartup.LanCheckGameId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (matches.Count == 0)
            {
                Abort($"No LAN session was found for \"{HostStartup.LanCheckGameId}\".");
                return null;
            }

            if (matches.Count == 1)
            {
                return matches[0];
            }

            using (LanSessionPickerDialog picker = new LanSessionPickerDialog(matches))
            {
                if (picker.ShowDialog() != DialogResult.OK)
                {
                    Abort("LAN session selection was cancelled.");
                    return null;
                }

                return picker.SelectedSession;
            }
        }

        private string ResolveGameId()
        {
            List<GameSummary> games = services.Library.List();
            GameSummary match = games.FirstOrDefault(g =>
                string.Equals(g.Id, HostStartup.GameId, StringComparison.OrdinalIgnoreCase))
                ?? games.FirstOrDefault(g =>
                string.Equals(g.Name, HostStartup.GameId, StringComparison.OrdinalIgnoreCase));
            return match?.Id;
        }

        private void LaunchWithProfile(SetupSnapshot openSnap)
        {
            int profileId = HostStartup.ProfileId;
            if (profileId <= 0 && !string.IsNullOrWhiteSpace(HostStartup.ProfileTitle))
            {
                List<ProfileSummary> profiles = services.Profiles.List();
                ProfileSummary byTitle = profiles.FirstOrDefault(p =>
                    string.Equals(p.Title, HostStartup.ProfileTitle, StringComparison.OrdinalIgnoreCase));
                if (byTitle == null)
                {
                    Abort($"Profile \"{HostStartup.ProfileTitle}\" was not found for {openSnap.GameName}.");
                    return;
                }
                profileId = byTitle.Id;
            }

            prompt?.SetStatus($"Loading profile {profileId}...");
            SetupSnapshot loaded = services.Profiles.Load(new ProfileRequest { ProfileId = profileId });

            bool missingDevices = NeedsDeviceAssignment(loaded);
            HostLog.Info($"CLI: profile {profileId} loaded (missingDevices={missingDevices}, canPlay={loaded.Flow.CanPlay}).");
            if (loaded.Flow.CanPlay)
            {
                StartPlay();
                StartSessionMonitor();
                return;
            }

            if (!missingDevices)
            {
                // All profile devices are connected, but a custom step or blocking check prevents auto-launch.
                ClosePrompt();
                form.ShowMainWindow();
                return;
            }

            // Gamepad enumeration runs asynchronously right after Setup.Open; give the initial scan a brief window
            // before concluding that profile devices are disconnected and prompting for reassignment.
            prompt?.SetStatus("Detecting profile devices...");
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(1500);
            profileWaitTimer?.Stop();
            profileWaitTimer?.Dispose();
            profileWaitTimer = new Timer { Interval = 150 };
            profileWaitTimer.Tick += (s, e) =>
            {
                if (cancelled || closing)
                {
                    StopProfileWaitTimer();
                    return;
                }

                SetupSnapshot current = services.Setup.Get() ?? loaded;
                bool stillMissing = NeedsDeviceAssignment(current);

                if (current.Flow.CanPlay)
                {
                    StopProfileWaitTimer();
                    StartPlay();
                    StartSessionMonitor();
                    return;
                }

                if (!stillMissing)
                {
                    StopProfileWaitTimer();
                    ClosePrompt();
                    form.ShowMainWindow();
                    return;
                }

                if (DateTime.UtcNow >= deadline)
                {
                    StopProfileWaitTimer();
                    ShowDeviceAssignFallback(current);
                }
            };
            profileWaitTimer.Start();
        }

        private void StopProfileWaitTimer()
        {
            profileWaitTimer?.Stop();
            profileWaitTimer?.Dispose();
            profileWaitTimer = null;
        }

        private void ShowDeviceAssignFallback(SetupSnapshot current)
        {
            prompt?.Hide();
            using (CliDeviceAssignDialog assignDialog = new CliDeviceAssignDialog(services, current))
            {
                if (assignDialog.ShowDialog() != DialogResult.OK)
                {
                    OnPromptCancelRequested(this, EventArgs.Empty);
                    return;
                }
            }

            SetupSnapshot afterAssign = services.Setup.Get();
            if (afterAssign?.Flow.CanPlay == true)
            {
                prompt?.Show();
                StartPlay();
                StartSessionMonitor();
            }
            else
            {
                // Devices are assigned, but a custom step or blocking check still requires the main UI.
                ClosePrompt();
                form.ShowMainWindow();
            }
        }

        internal static bool NeedsDeviceAssignment(SetupSnapshot snap) =>
            snap.Screens.SelectMany(s => s.Slots).Any(sl => sl.Expected && string.IsNullOrEmpty(sl.PlayerId))
            || snap.Players.Count == 0;

        private void LaunchWithPreset(SetupSnapshot openSnap)
        {
            string presetLabel = !string.IsNullOrWhiteSpace(HostStartup.Preset)
                ? HostStartup.Preset
                : "default";
            prompt?.SetStatus($"Applying preset '{presetLabel}'...");

            List<SetupDevice> assignableDevices = openSnap.Devices
                .Where(d => d.Revealed && !d.NeedsButtonPress && d.Kind != DeviceKind.RawMouse)
                .ToList();

            CliPresetResolver.ResolvedPreset resolved = CliPresetResolver.Resolve(
                HostStartup.Preset,
                HostStartup.Layout,
                HostStartup.Players,
                Math.Max(1, assignableDevices.Count));

            SetupSnapshot snap = services.Setup.SetLayout(new SetLayoutRequest
            {
                ScreenIndex = 0,
                Layout = resolved.Layout,
            });

            int slotCount = snap.Screens.FirstOrDefault()?.Slots.Count ?? resolved.TargetPlayers;
            int targetPlayers = Math.Min(resolved.TargetPlayers, slotCount);
            if (targetPlayers > 0 && snap.Screens.Count > 0)
            {
                AssignPresetDevices(snap, targetPlayers);
                snap = services.Setup.Get() ?? snap;
            }

            if (snap.Flow.CanPlay)
            {
                StartPlay();
                return;
            }

            // If custom steps or missing devices prevent immediate launch, hand off cleanly to the main UI.
            ClosePrompt();
            form.ShowMainWindow();
        }

        private void AssignPresetDevices(SetupSnapshot snap, int targetPlayers)
        {
            if (targetPlayers >= (snap.Screens[0].Slots?.Count ?? 0))
            {
                services.Setup.AutoFill();
                return;
            }

            HashSet<string> assignedDeviceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int slot = 0; slot < snap.Screens[0].Slots.Count && assignedDeviceIds.Count < targetPlayers; slot++)
            {
                SetupSnapshot current = services.Setup.Get() ?? snap;
                SetupDevice next = current.Devices.FirstOrDefault(d =>
                    d.Revealed && !d.NeedsButtonPress && d.Kind != DeviceKind.RawMouse && !assignedDeviceIds.Contains(d.Id));
                if (next == null)
                {
                    break;
                }

                services.Setup.AssignToSlot(new AssignToSlotRequest
                {
                    DeviceId = next.Id,
                    ScreenIndex = 0,
                    SlotIndex = slot,
                });
                assignedDeviceIds.Add(next.Id);
            }
        }

        private void StartPlay()
        {
            if (handlerStarted || cancelled || closing)
            {
                return;
            }

            handlerStarted = true;
            lastObservedState = SessionState.Launching;
            prompt?.AllowBackgroundSession();
            prompt?.SetStatus("Starting game instances...");
            HostLog.Info("CLI: calling Session.Play().");
            services.Session.Play();
        }

        private void StartSessionMonitor()
        {
            if (!handlerStarted || cancelled || closing)
            {
                return;
            }

            pollTimer?.Stop();
            pollTimer?.Dispose();
            pollTimer = new Timer { Interval = 500 };
            pollTimer.Tick += OnPollTick;
            pollTimer.Start();
        }

        private void OnPollTick(object sender, EventArgs e)
        {
            if (services == null || cancelled || closing)
            {
                return;
            }

            SessionSnapshot session = services.Session.Get();
            if (session.State == lastObservedState)
            {
                return;
            }

            lastObservedState = session.State;
            switch (session.State)
            {
                case SessionState.Launching:
                    handlerStarted = true;
                    prompt?.AllowBackgroundSession();
                    prompt?.SetStatus("Starting game instances...");
                    break;
                case SessionState.Running:
                    handlerStarted = true;
                    prompt?.AllowBackgroundSession();
                    prompt?.SetHeadline(string.IsNullOrWhiteSpace(session.GameName) ? "Setup finished" : $"{session.GameName} — Setup finished");
                    prompt?.SetStatus("Game instances are ready. Press Ctrl+Q to clean up and close.");
                    break;
                case SessionState.Ending:
                    if (handlerStarted)
                    {
                        prompt?.SetCleaningUp();
                    }
                    break;
                case SessionState.Setup:
                case SessionState.Idle:
                    if (handlerStarted)
                    {
                        FinishAndClose();
                    }
                    break;
            }
        }

        private void FinishAndClose()
        {
            if (closing)
            {
                return;
            }

            closing = true;
            pollTimer?.Stop();
            prompt?.SetHeadline("Cleanup finished");
            prompt?.SetStatus("Closing Nucleus Co-op...");

            cleanupCloseTimer?.Stop();
            cleanupCloseTimer?.Dispose();
            cleanupCloseTimer = new Timer { Interval = 700 };
            cleanupCloseTimer.Tick += (s, e) =>
            {
                cleanupCloseTimer?.Stop();
                cleanupCloseTimer?.Dispose();
                cleanupCloseTimer = null;

                ClosePrompt();
                if (!form.IsDisposed)
                {
                    form.CloseWindow();
                }
            };
            cleanupCloseTimer.Start();
        }

        private void Abort(string message)
        {
            StopProfileWaitTimer();
            ClosePrompt();
            pollTimer?.Stop();
            MessageBox.Show(message, "Nucleus Co-op CLI", MessageBoxButtons.OK, MessageBoxIcon.Error);
            if (!form.IsDisposed)
            {
                form.CloseWindow();
            }
        }

        private void OnPromptCancelRequested(object sender, EventArgs e)
        {
            if (closing)
            {
                return;
            }

            StopProfileWaitTimer();

            if (handlerStarted && services != null)
            {
                SessionState state = services.Session.Get().State;
                if (state == SessionState.Launching || state == SessionState.Running || state == SessionState.Ending)
                {
                    prompt?.SetCleaningUp();
                    if (state != SessionState.Ending)
                    {
                        try
                        {
                            services.Session.Stop();
                        }
                        catch (Exception ex)
                        {
                            HostLog.Warning($"CLI stop failed: {ex.Message}");
                        }
                    }
                    return;
                }
            }

            cancelled = true;
            pollTimer?.Stop();
            ClosePrompt();
            if (!form.IsDisposed)
            {
                form.CloseWindow();
            }
        }

        private void ClosePrompt()
        {
            if (prompt == null || prompt.IsDisposed)
            {
                return;
            }

            prompt.CancelRequested -= OnPromptCancelRequested;
            prompt.AllowCloseNow();
            prompt.Dispose();
            prompt = null;
        }

        public void Dispose()
        {
            StopProfileWaitTimer();
            pollTimer?.Stop();
            pollTimer?.Dispose();
            cleanupCloseTimer?.Stop();
            cleanupCloseTimer?.Dispose();
            ClosePrompt();
        }
    }
}
