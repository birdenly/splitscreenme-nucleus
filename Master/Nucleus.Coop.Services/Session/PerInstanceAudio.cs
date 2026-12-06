using System;
using System.Collections.Generic;
using NAudio.CoreAudioApi;
using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services.Setup;
using Nucleus.Coop.Services.Startup;
using Nucleus.Gaming.Tools.AudioReroute;

namespace Nucleus.Coop.Services.Session
{
    /// <summary>
    /// Live per-PID audio control using Windows Core Audio (NAudio.CoreAudioApi) for Mute/Volume
    /// and Nucleus's AudioReroute for per-process output device switching.
    /// </summary>
    internal sealed class PerInstanceAudio
    {
        internal sealed class TrackedAudio
        {
            public bool Muted;
            public int Volume = 100;
            public string OutputDeviceId = AudioOutputs.Default;
            public bool PendingApply;
        }

        private readonly Dictionary<int, TrackedAudio> byPid = new Dictionary<int, TrackedAudio>();

        public void Clear()
        {
            byPid.Clear();
        }

        public TrackedAudio GetCached(int pid, string? initialOutputId = null)
        {
            if (!byPid.TryGetValue(pid, out TrackedAudio? state))
            {
                state = new TrackedAudio
                {
                    Muted = false,
                    Volume = 100,
                    OutputDeviceId = string.IsNullOrWhiteSpace(initialOutputId) ? AudioOutputs.Default : initialOutputId!,
                };
                byPid[pid] = state;
            }
            return state;
        }

        public InstanceAudioState Read(int playerNumber, int pid, AudioOutputs outputs, string? initialOutputId = null)
        {
            outputs.Refresh();
            TrackedAudio tracked = GetCached(pid, initialOutputId);

            bool hasSession = TryReadCoreAudio(pid, out bool liveMuted, out int liveVolume);
            if (hasSession && !tracked.PendingApply)
            {
                tracked.Muted = liveMuted;
                tracked.Volume = liveVolume;
            }

            return new InstanceAudioState
            {
                PlayerNumber = playerNumber,
                ProcessId = pid,
                Muted = tracked.Muted,
                Volume = tracked.Volume,
                OutputDeviceId = tracked.OutputDeviceId,
                HasAudioSession = hasSession,
                Outputs = new List<SettingChoice>(outputs.Current),
            };
        }

        public InstanceAudioState Apply(
            int playerNumber,
            int pid,
            AudioOutputs outputs,
            bool? muted,
            int? volume,
            string? outputDeviceId,
            string? initialOutputId = null)
        {
            outputs.Refresh();
            TrackedAudio tracked = GetCached(pid, initialOutputId);

            if (muted.HasValue)
            {
                tracked.Muted = muted.Value;
            }

            if (volume.HasValue)
            {
                tracked.Volume = Math.Max(0, Math.Min(100, volume.Value));
            }

            if (!string.IsNullOrWhiteSpace(outputDeviceId))
            {
                string normalized = outputDeviceId!.Trim();
                tracked.OutputDeviceId = normalized;
                try
                {
                    string targetId = string.Equals(normalized, AudioOutputs.Default, StringComparison.OrdinalIgnoreCase)
                        ? string.Empty
                        : normalized;
                    AudioReroute.SwitchProcessTo(targetId, AudioReroute.ERole.ERole_enum_count, AudioReroute.EDataFlow.eRender, (uint)pid);
                }
                catch (Exception ex)
                {
                    ServiceLog.Warn($"session audio: failed to switch output for PID {pid} to '{normalized}'", ex);
                }
            }

            bool applied = TryWriteCoreAudio(pid, tracked.Muted, tracked.Volume);
            tracked.PendingApply = !applied;

            return new InstanceAudioState
            {
                PlayerNumber = playerNumber,
                ProcessId = pid,
                Muted = tracked.Muted,
                Volume = tracked.Volume,
                OutputDeviceId = tracked.OutputDeviceId,
                HasAudioSession = applied,
                Outputs = new List<SettingChoice>(outputs.Current),
            };
        }

        /// <summary>Re-applies any pending mute/volume for PIDs whose Windows audio session appeared after the user adjusted it.</summary>
        public void SyncPending()
        {
            foreach (KeyValuePair<int, TrackedAudio> kv in byPid)
            {
                if (!kv.Value.PendingApply)
                {
                    continue;
                }

                if (TryWriteCoreAudio(kv.Key, kv.Value.Muted, kv.Value.Volume))
                {
                    kv.Value.PendingApply = false;
                }
            }
        }

        private static bool TryReadCoreAudio(int pid, out bool muted, out int volume)
        {
            muted = false;
            volume = 100;
            uint targetPid = (uint)pid;
            bool found = false;

            try
            {
                using (MMDeviceEnumerator enumerator = new MMDeviceEnumerator())
                {
                    MMDeviceCollection devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
                    for (int d = 0; d < devices.Count; d++)
                    {
                        using (MMDevice device = devices[d])
                        {
                            if (found) continue;

                            SessionCollection? sessions = device.AudioSessionManager?.Sessions;
                            if (sessions == null) continue;

                            for (int i = 0; i < sessions.Count; i++)
                            {
                                using (AudioSessionControl session = sessions[i])
                                {
                                    if (!found && session.GetProcessID == targetPid)
                                    {
                                        muted = session.SimpleAudioVolume.Mute;
                                        volume = (int)Math.Round(session.SimpleAudioVolume.Volume * 100f);
                                        found = true;
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ServiceLog.Warn($"session audio: failed to read CoreAudio for PID {pid}", ex);
            }

            return found;
        }

        private static bool TryWriteCoreAudio(int pid, bool muted, int volume)
        {
            uint targetPid = (uint)pid;
            float scalar = Math.Max(0f, Math.Min(1f, volume / 100f));
            bool foundAny = false;

            try
            {
                using (MMDeviceEnumerator enumerator = new MMDeviceEnumerator())
                {
                    MMDeviceCollection devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
                    for (int d = 0; d < devices.Count; d++)
                    {
                        using (MMDevice device = devices[d])
                        {
                            SessionCollection? sessions = device.AudioSessionManager?.Sessions;
                            if (sessions == null) continue;

                            for (int i = 0; i < sessions.Count; i++)
                            {
                                using (AudioSessionControl session = sessions[i])
                                {
                                    if (session.GetProcessID == targetPid)
                                    {
                                        session.SimpleAudioVolume.Mute = muted;
                                        session.SimpleAudioVolume.Volume = scalar;
                                        foundAny = true;
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ServiceLog.Warn($"session audio: failed to write CoreAudio for PID {pid}", ex);
            }

            return foundAny;
        }
    }
}
