using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Nucleus.Bridge;
using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services.Setup;
using Nucleus.Coop.Services.Startup;
using Nucleus.Gaming;
using Nucleus.Gaming.Coop;

namespace Nucleus.Coop.Services.Lan
{
    /// <summary>Best-effort IPv4 LAN beacons and peer identity aggregation. It never owns or starts a game session.</summary>
    internal sealed class LanSessionService : ILanSessionService, IDisposable
    {
        internal const int Port = 28991;
        private static readonly TimeSpan BeaconPeriod = TimeSpan.FromSeconds(1.5);
        private static readonly TimeSpan DiscoveryWindow = TimeSpan.FromMilliseconds(1800);
        private readonly IBridgeEvents events;
        private readonly SetupSession setup;
        private readonly object gate = new object();
        private readonly Dictionary<string, List<string>> joinedPeerKeys = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        private CancellationTokenSource? broadcastCancellation;
        private LanSessionInfo? broadcastSession;
        private List<string>? activeHostSessionKeys;
        private LanSessionInfo? pendingJoinSession;
        private string? activeJoinPeerId;
        private List<LanSessionInfo> discovered = new List<LanSessionInfo>();

        public LanSessionService(IBridgeEvents events, SetupSession setup)
        {
            this.events = events;
            this.setup = setup;
            setup.OpenChanged += OnSetupChanged;
        }

        public LanDiscoverySnapshot Get() => Snapshot();

        public async Task<LanDiscoverySnapshot> Discover(CancellationToken cancellationToken)
        {
            List<LanSessionInfo> result = await Task.Run(() => DiscoverBlocking(cancellationToken), cancellationToken).ConfigureAwait(false);
            lock (gate)
            {
                discovered = result;
            }

            events.Emit(new LanSessionChanged { Snapshot = Snapshot() });
            return Snapshot();
        }

        public LanBroadcastState StartBroadcast()
        {
            setup.EnsureOpen();
            LanSessionInfo session = setup.BuildLanSessionInfo();
            StopBroadcast();

            CancellationTokenSource cancellation = new CancellationTokenSource();
            lock (gate)
            {
                broadcastSession = session;
                activeHostSessionKeys = null;
                joinedPeerKeys.Clear();
                broadcastCancellation = cancellation;
            }

            _ = Task.Run(() => BroadcastLoop(session, cancellation.Token), cancellation.Token);
            _ = Task.Run(() => HostListenLoop(session.SessionId, cancellation.Token), cancellation.Token);
            events.Emit(new LanSessionChanged { Snapshot = Snapshot() });
            return BroadcastState();
        }

        public LanBroadcastState StopBroadcast()
        {
            CancellationTokenSource? cancellation;
            lock (gate)
            {
                cancellation = broadcastCancellation;
                broadcastCancellation = null;
                broadcastSession = null;
                activeHostSessionKeys = null;
                joinedPeerKeys.Clear();
            }

            if (cancellation != null)
            {
                cancellation.Cancel();
                cancellation.Dispose();
            }

            events.Emit(new LanSessionChanged { Snapshot = Snapshot() });
            return BroadcastState();
        }

        public LanCheckResult Check(LanCheckRequest request)
        {
            LanSessionInfo remote = request?.Session ?? new LanSessionInfo();
            GenericGameInfo? local = null;
            List<string> localKeys = new List<string>();

            if (!string.IsNullOrWhiteSpace(remote.GameId) && GameManager.Instance?.Games != null)
            {
                GameManager.Instance.Games.TryGetValue(remote.GameId, out local);
            }

            if (setup.IsOpen && string.Equals(setup.Game?.GameGuid, remote.GameId, StringComparison.OrdinalIgnoreCase))
            {
                localKeys = LanSessionRules.IdentityKeys(SetupSnapshotBuilder.Build(setup));
            }

            LanCheckResult result = LanSessionRules.Check(remote, local, localKeys, Globals.Version);
            lock (gate)
            {
                if (result.CanContinue && !string.IsNullOrWhiteSpace(remote.SessionId) && !string.IsNullOrWhiteSpace(remote.GameId))
                {
                    pendingJoinSession = remote;
                }
            }

            return result;
        }

        /// <summary>Called when a game session starts on this PC: locks host keys if broadcasting, or notifies the joined host.</summary>
        public void OnSessionStarted(SetupSnapshot snapshot)
        {
            List<string> keys = LanSessionRules.IdentityKeys(snapshot);
            LanSessionInfo? targetHost = null;
            string? peerId = null;

            lock (gate)
            {
                if (broadcastSession != null && string.Equals(broadcastSession.GameId, snapshot.GameId, StringComparison.OrdinalIgnoreCase))
                {
                    activeHostSessionKeys = keys;
                }

                if (pendingJoinSession != null && string.Equals(pendingJoinSession.GameId, snapshot.GameId, StringComparison.OrdinalIgnoreCase))
                {
                    targetHost = pendingJoinSession;
                    activeJoinPeerId = Guid.NewGuid().ToString("N");
                    peerId = activeJoinPeerId;
                }
            }

            if (targetHost != null && peerId != null)
            {
                SendPeerNotification("join", targetHost, peerId, keys);
            }
        }

        /// <summary>Called when the game session ends on this PC: stops host broadcast or notifies the joined host of departure.</summary>
        public void OnSessionEnded()
        {
            LanSessionInfo? targetHost;
            string? peerId;

            lock (gate)
            {
                targetHost = pendingJoinSession;
                peerId = activeJoinPeerId;
                pendingJoinSession = null;
                activeJoinPeerId = null;
            }

            if (targetHost != null && peerId != null)
            {
                SendPeerNotification("leave", targetHost, peerId, new List<string>());
            }

            StopBroadcast();
        }

        private LanSessionInfo? BuildLiveBroadcastSession()
        {
            LanSessionInfo? baseSession;
            List<string>? hostKeys;
            List<string> peerKeys;

            lock (gate)
            {
                if (broadcastSession == null)
                {
                    return null;
                }

                baseSession = broadcastSession;
                hostKeys = activeHostSessionKeys?.ToList();
                peerKeys = joinedPeerKeys.Values.SelectMany(k => k).ToList();
            }

            if (hostKeys == null)
            {
                if (setup.IsOpen && string.Equals(setup.Game?.GameGuid, baseSession.GameId, StringComparison.OrdinalIgnoreCase))
                {
                    hostKeys = LanSessionRules.IdentityKeys(SetupSnapshotBuilder.Build(setup));
                }
                else
                {
                    hostKeys = baseSession.IdentityKeys ?? new List<string>();
                }
            }

            List<string> combinedKeys = hostKeys
                .Concat(peerKeys)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new LanSessionInfo
            {
                SessionId = baseSession.SessionId,
                MachineName = baseSession.MachineName,
                IpAddress = baseSession.IpAddress,
                GameId = baseSession.GameId,
                GameName = baseSession.GameName,
                NucleusVersion = baseSession.NucleusVersion,
                HandlerVersion = baseSession.HandlerVersion,
                IdentityKeys = combinedKeys,
            };
        }

        private void BroadcastLoop(LanSessionInfo initialSession, CancellationToken cancellationToken)
        {
            try
            {
                using (UdpClient sender = new UdpClient())
                {
                    sender.EnableBroadcast = true;
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        LanSessionInfo current = BuildLiveBroadcastSession() ?? initialSession;
                        byte[] bytes = BuildAnnounceBytes(current);
                        foreach (IPEndPoint endpoint in BroadcastEndPoints())
                        {
                            try
                            {
                                sender.Send(bytes, bytes.Length, endpoint);
                            }
                            catch (SocketException)
                            {
                            }
                        }

                        cancellationToken.WaitHandle.WaitOne(BeaconPeriod);
                    }
                }
            }
            catch (ObjectDisposedException)
            {
            }
            catch (SocketException ex)
            {
                ServiceLog.Warn("lan: broadcast socket failed", ex);
            }
            catch (Exception ex)
            {
                ServiceLog.Warn("lan: broadcast loop failed", ex);
            }
        }

        private void HostListenLoop(string hostSessionId, CancellationToken cancellationToken)
        {
            try
            {
                using (UdpClient receiver = new UdpClient())
                {
                    receiver.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    receiver.Client.Bind(new IPEndPoint(IPAddress.Any, Port));
                    receiver.Client.ReceiveTimeout = 250;

                    while (!cancellationToken.IsCancellationRequested)
                    {
                        try
                        {
                            IPEndPoint remoteEndpoint = new IPEndPoint(IPAddress.Any, 0);
                            byte[] bytes = receiver.Receive(ref remoteEndpoint);
                            LanEnvelope? envelope = JsonConvert.DeserializeObject<LanEnvelope>(Encoding.UTF8.GetString(bytes));
                            if (envelope == null || envelope.Kind != "nucleus-lan-session" || envelope.Protocol != 1)
                            {
                                continue;
                            }

                            if (envelope.Action == "discover")
                            {
                                LanSessionInfo? current = BuildLiveBroadcastSession();
                                if (current != null)
                                {
                                    byte[] reply = BuildAnnounceBytes(current);
                                    receiver.Send(reply, reply.Length, new IPEndPoint(remoteEndpoint.Address, Port));
                                }
                            }
                            else if (envelope.Action == "join" &&
                                     string.Equals(envelope.TargetSessionId, hostSessionId, StringComparison.OrdinalIgnoreCase) &&
                                     !string.IsNullOrWhiteSpace(envelope.PeerSessionId))
                            {
                                lock (gate)
                                {
                                    joinedPeerKeys[envelope.PeerSessionId!] = (envelope.IdentityKeys ?? new List<string>()).ToList();
                                }

                                events.Emit(new LanSessionChanged { Snapshot = Snapshot() });
                            }
                            else if (envelope.Action == "leave" &&
                                     string.Equals(envelope.TargetSessionId, hostSessionId, StringComparison.OrdinalIgnoreCase) &&
                                     !string.IsNullOrWhiteSpace(envelope.PeerSessionId))
                            {
                                lock (gate)
                                {
                                    joinedPeerKeys.Remove(envelope.PeerSessionId!);
                                }

                                events.Emit(new LanSessionChanged { Snapshot = Snapshot() });
                            }
                        }
                        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut)
                        {
                        }
                        catch (JsonException)
                        {
                        }
                        catch (FormatException)
                        {
                        }
                    }
                }
            }
            catch (ObjectDisposedException)
            {
            }
            catch (SocketException ex)
            {
                ServiceLog.Warn("lan: host listen socket failed", ex);
            }
            catch (Exception ex)
            {
                ServiceLog.Warn("lan: host listen loop failed", ex);
            }
        }

        private static byte[] BuildAnnounceBytes(LanSessionInfo session) =>
            Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new LanEnvelope
            {
                Action = "announce",
                Session = session,
                TimestampUtcTicks = DateTime.UtcNow.Ticks,
            }));

        private static void SendPeerNotification(string action, LanSessionInfo targetHost, string peerId, List<string> keys)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new LanEnvelope
                    {
                        Action = action,
                        TargetSessionId = targetHost.SessionId,
                        PeerSessionId = peerId,
                        IdentityKeys = keys,
                        TimestampUtcTicks = DateTime.UtcNow.Ticks,
                    }));

                    using (UdpClient client = new UdpClient())
                    {
                        client.EnableBroadcast = true;
                        if (IPAddress.TryParse(targetHost.IpAddress, out IPAddress? hostIp) && !IPAddress.IsLoopback(hostIp) && !hostIp.Equals(IPAddress.Any))
                        {
                            try
                            {
                                client.Send(bytes, bytes.Length, new IPEndPoint(hostIp, Port));
                            }
                            catch (SocketException)
                            {
                            }
                        }

                        foreach (IPEndPoint endpoint in BroadcastEndPoints())
                        {
                            try
                            {
                                client.Send(bytes, bytes.Length, endpoint);
                            }
                            catch (SocketException)
                            {
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    ServiceLog.Warn($"lan: failed to send {action} packet", ex);
                }
            });
        }

        private static List<LanSessionInfo> DiscoverBlocking(CancellationToken cancellationToken)
        {
            DateTime deadline = DateTime.UtcNow + DiscoveryWindow;
            Dictionary<string, LanSessionInfo> sessions = new Dictionary<string, LanSessionInfo>(StringComparer.OrdinalIgnoreCase);
            using (UdpClient receiver = new UdpClient())
            {
                receiver.EnableBroadcast = true;
                receiver.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                receiver.Client.Bind(new IPEndPoint(IPAddress.Any, Port));
                receiver.Client.ReceiveTimeout = 200;

                SendDiscoverProbe(receiver);

                while (!cancellationToken.IsCancellationRequested && DateTime.UtcNow < deadline)
                {
                    try
                    {
                        IPEndPoint endpoint = new IPEndPoint(IPAddress.Any, 0);
                        byte[] bytes = receiver.Receive(ref endpoint);
                        LanEnvelope? envelope = JsonConvert.DeserializeObject<LanEnvelope>(Encoding.UTF8.GetString(bytes));
                        LanSessionInfo? session = envelope?.Kind == "nucleus-lan-session" && envelope.Protocol == 1 && envelope.Action == "announce"
                            ? envelope.Session
                            : null;
                        if (session == null || string.IsNullOrWhiteSpace(session.SessionId))
                        {
                            continue;
                        }

                        // Prefer the real UDP packet source IP over the sender's self-reported adapter IP.
                        string sourceIp = endpoint.Address != null && !endpoint.Address.Equals(IPAddress.Any)
                            ? endpoint.Address.ToString()
                            : "";
                        session.IpAddress = !string.IsNullOrWhiteSpace(sourceIp) ? sourceIp : session.IpAddress;
                        sessions[session.SessionId] = session;
                    }
                    catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut)
                    {
                    }
                    catch (JsonException)
                    {
                    }
                    catch (FormatException)
                    {
                    }
                }
            }

            return sessions.Values.OrderBy(s => s.MachineName).ThenBy(s => s.GameName).ToList();
        }

        private static void SendDiscoverProbe(UdpClient client)
        {
            byte[] probe = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new LanEnvelope
            {
                Action = "discover",
                TimestampUtcTicks = DateTime.UtcNow.Ticks,
            }));

            foreach (IPEndPoint endpoint in BroadcastEndPoints())
            {
                try
                {
                    client.Send(probe, probe.Length, endpoint);
                }
                catch (SocketException)
                {
                }
            }
        }

        private static List<IPEndPoint> BroadcastEndPoints()
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<IPEndPoint> targets = new List<IPEndPoint>();

            void AddTarget(IPAddress addr)
            {
                string key = addr.ToString();
                if (seen.Add(key))
                {
                    targets.Add(new IPEndPoint(addr, Port));
                }
            }

            try
            {
                foreach (NetworkInterface network in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (network.OperationalStatus != OperationalStatus.Up || network.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    {
                        continue;
                    }

                    foreach (UnicastIPAddressInformation unicast in network.GetIPProperties().UnicastAddresses)
                    {
                        if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(unicast.Address))
                        {
                            continue;
                        }

                        byte[] ipBytes = unicast.Address.GetAddressBytes();
                        byte[]? maskBytes = unicast.IPv4Mask?.GetAddressBytes();
                        if (maskBytes != null && maskBytes.Length == 4)
                        {
                            byte[] broadcastBytes = new byte[4];
                            for (int i = 0; i < 4; i++)
                            {
                                broadcastBytes[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
                            }
                            AddTarget(new IPAddress(broadcastBytes));
                        }
                    }
                }
            }
            catch
            {
            }

            AddTarget(IPAddress.Broadcast);
            return targets;
        }

        private LanDiscoverySnapshot Snapshot()
        {
            LanBroadcastState broadcast = BroadcastState();
            return new LanDiscoverySnapshot
            {
                Broadcast = broadcast,
                Sessions = discovered.ToList(),
            };
        }

        private LanBroadcastState BroadcastState()
        {
            LanSessionInfo? live = BuildLiveBroadcastSession();
            return new LanBroadcastState
            {
                Enabled = live != null,
                Session = live,
            };
        }

        private void OnSetupChanged()
        {
            if (!setup.IsOpen && !setup.SessionActive)
            {
                StopBroadcast();
                lock (gate)
                {
                    pendingJoinSession = null;
                    activeJoinPeerId = null;
                }
            }
            else
            {
                lock (gate)
                {
                    if (pendingJoinSession != null && !string.Equals(pendingJoinSession.GameId, setup.Game?.GameGuid, StringComparison.OrdinalIgnoreCase))
                    {
                        pendingJoinSession = null;
                        activeJoinPeerId = null;
                    }
                }
            }
        }

        internal static string LocalIpAddressForExtension()
        {
            try
            {
                foreach (NetworkInterface network in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (network.OperationalStatus != OperationalStatus.Up || network.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    {
                        continue;
                    }

                    foreach (UnicastIPAddressInformation address in network.GetIPProperties().UnicastAddresses)
                    {
                        if (address.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address.Address))
                        {
                            return address.Address.ToString();
                        }
                    }
                }
            }
            catch
            {
            }

            return "";
        }

        public void Dispose()
        {
            setup.OpenChanged -= OnSetupChanged;
            StopBroadcast();
        }

        private sealed class LanEnvelope
        {
            public string Kind { get; set; } = "nucleus-lan-session";
            public int Protocol { get; set; } = 1;
            public string Action { get; set; } = "announce";
            public LanSessionInfo? Session { get; set; }
            public string? TargetSessionId { get; set; }
            public string? PeerSessionId { get; set; }
            public List<string>? IdentityKeys { get; set; }
            public long TimestampUtcTicks { get; set; }
        }
    }

    internal static class LanSetupExtensions
    {
        public static LanSessionInfo BuildLanSessionInfo(this SetupSession setup)
        {
            SetupSnapshot snapshot = SetupSnapshotBuilder.Build(setup);
            return new LanSessionInfo
            {
                SessionId = Guid.NewGuid().ToString("N"),
                MachineName = Environment.MachineName,
                IpAddress = LanSessionService.LocalIpAddressForExtension(),
                GameId = snapshot.GameId,
                GameName = snapshot.GameName,
                NucleusVersion = Globals.Version,
                HandlerVersion = GameProfile.Game?.Hub.Handler.Version >= 0 ? GameProfile.Game.Hub.Handler.Version : (int?)null,
                IdentityKeys = LanSessionRules.IdentityKeys(snapshot),
            };
        }
    }
}
