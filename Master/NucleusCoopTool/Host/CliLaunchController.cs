using Nucleus.Bridge;
using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services;
using Nucleus.Coop.Services.Setup;
using Nucleus.Gaming.Coop;
using System;
using System.Collections.Generic;
using System.Linq;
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
        private Timer pollTimer;
        private Timer cleanupCloseTimer;
        private NucleusServiceSet services;
        private bool cancelled;
        private bool handlerStarted;
        private bool closing;
        private DateTime startedAt;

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

            startedAt = DateTime.UtcNow;
            prompt = new CliLaunchPrompt();
            prompt.CancelRequested += OnPromptCancelRequested;
            prompt.Show();
            prompt.Refresh();
            Application.DoEvents();
        }

        public void OnServicesReady(NucleusServiceSet serviceSet)
        {
            if (!HostStartup.IsAutoLaunch || cancelled || closing)
            {
                return;
            }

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
            string gameId = ResolveGameId();
            if (gameId == null)
            {
                Abort($"The game \"{HostStartup.GameId}\" was not found in your Nucleus library.");
                return;
            }

            SetupSnapshot snap = services.Setup.Open(new GameRequest { GameId = gameId });
            prompt?.SetGameName(snap.GameName);

            if (HostStartup.ProfileId > 0 || !string.IsNullOrWhiteSpace(HostStartup.ProfileTitle))
            {
                LaunchWithProfile(snap);
            }
            else
            {
                LaunchWithPreset(snap);
            }

            StartSessionMonitor();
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

            // CLI profile launches always start automatically once all profile devices match.
            GameProfile.AutoPlay = true;

            if (loaded.Flow.CanPlay)
            {
                StartPlay();
            }
            else
            {
                prompt?.SetStatus("Waiting for profile devices... press a button or key on each device when prompted.");
            }
        }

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
            handlerStarted = true;
            prompt?.AllowBackgroundSession();
            prompt?.SetStatus("Starting game instances...");
            services.Session.Play();
        }

        private void StartSessionMonitor()
        {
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
                    prompt?.SetStatus("Game instances are ready. This window will close when the session ends.");
                    break;
                case SessionState.Ending:
                    if (handlerStarted)
                    {
                        prompt?.SetStatus("Ending session...");
                    }
                    break;
                case SessionState.Setup:
                case SessionState.Idle:
                    if (handlerStarted)
                    {
                        FinishAndClose();
                    }
                    else if ((DateTime.UtcNow - startedAt).TotalSeconds > 10)
                    {
                        prompt?.SetStatus("Still waiting for profile devices. Connect them and press a button or key on each device.");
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
            ClosePrompt();

            cleanupCloseTimer?.Stop();
            cleanupCloseTimer?.Dispose();
            cleanupCloseTimer = new Timer { Interval = 1200 };
            cleanupCloseTimer.Tick += (s, e) =>
            {
                cleanupCloseTimer?.Stop();
                cleanupCloseTimer?.Dispose();
                cleanupCloseTimer = null;

                if (!form.IsDisposed)
                {
                    form.CloseWindow();
                }
            };
            cleanupCloseTimer.Start();
        }

        private void Abort(string message)
        {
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
            cancelled = true;
            pollTimer?.Stop();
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
            prompt.Close();
            prompt.Dispose();
            prompt = null;
        }

        public void Dispose()
        {
            pollTimer?.Stop();
            pollTimer?.Dispose();
            cleanupCloseTimer?.Stop();
            cleanupCloseTimer?.Dispose();
            ClosePrompt();
        }
    }
}
