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
        private static readonly TimeSpan JoinHeartbeatPeriod = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan PeerTtl = TimeSpan.FromSeconds(35);
        private readonly IBridgeEvents events;
        private readonly SetupSession setup;
        private readonly object gate = new object();
        private readonly Dictionary<string, JoinedPeer> joinedPeers = new Dictionary<string, JoinedPeer>(StringComparer.OrdinalIgnoreCase);
        private CancellationTokenSource? broadcastCancellation;
        private CancellationTokenSource? joinHeartbeatCancellation;
        private LanSessionInfo? broadcastSession;
        private List<string> liveHostKeys = new List<string>();
        private List<string> liveHostNicknames = new List<string>();
        private bool hostKeysLockedForSession;
        private LanSessionInfo? pendingJoinSession;
        private bool joinSetupWasOpened;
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
                if (pendingJoinSession != null)
                {
                    LanSessionInfo? refreshed = result.FirstOrDefault(s =>
                        string.Equals(s.SessionId, pendingJoinSession.SessionId, StringComparison.OrdinalIgnoreCase));
                    if (refreshed != null)
                    {
                        pendingJoinSession = refreshed;
                    }
                }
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
                liveHostKeys = (session.IdentityKeys ?? new List<string>()).ToList();
                liveHostNicknames = (session.PlayerNicknames ?? new List<string>()).ToList();
                hostKeysLockedForSession = false;
                joinedPeers.Clear();
                broadcastCancellation = cancellation;
            }

            Task broadcastTask = Task.Run(() => BroadcastLoop(session, cancellation.Token), cancellation.Token);
            Task listenTask = Task.Run(() => HostListenLoop(session.SessionId, cancellation.Token), cancellation.Token);
            _ = Task.WhenAll(broadcastTask, listenTask).ContinueWith(_ =>
            {
                try { cancellation.Dispose(); } catch { }
            }, TaskScheduler.Default);
            events.Emit(new LanSessionChanged { Snapshot = Snapshot() });
            return BroadcastState();
        }

        public LanBroadcastState StopBroadcast()
        {
            CancellationTokenSource? cancellation;
            bool hadBroadcast;
            lock (gate)
            {
                hadBroadcast = broadcastSession != null || broadcastCancellation != null;
                cancellation = broadcastCancellation;
                broadcastCancellation = null;
                broadcastSession = null;
                liveHostKeys = new List<string>();
                liveHostNicknames = new List<string>();
                hostKeysLockedForSession = false;
                joinedPeers.Clear();
            }

            if (cancellation != null)
            {
                try { cancellation.Cancel(); } catch (ObjectDisposedException) { }
            }

            if (hadBroadcast)
            {
                events.Emit(new LanSessionChanged { Snapshot = Snapshot() });
            }

            return BroadcastState();
        }

        public LanCheckResult Check(LanCheckRequest request)
        {
            LanSessionInfo remote = request?.Session ?? new LanSessionInfo();
            GenericGameInfo? local = null;
            SetupSnapshot? localSnapshot = null;
            List<string> localKeys = new List<string>();

            if (!string.IsNullOrWhiteSpace(remote.GameId) && GameManager.Instance?.Games != null)
            {
                GameManager.Instance.Games.TryGetValue(remote.GameId, out local);
            }

            if (setup.IsOpen && string.Equals(setup.Game?.GameGuid, remote.GameId, StringComparison.OrdinalIgnoreCase))
            {
                // Fetch the host's latest session state (including any newly joined PCs) via a fast unicast probe.
                LanSessionInfo? fresh = TryRefreshHostUnicast(remote);
                if (fresh != null)
                {
                    remote = fresh;
                    bool updatedJoin = false;
                    lock (gate)
                    {
                        if (pendingJoinSession != null &&
                            string.Equals(pendingJoinSession.SessionId, fresh.SessionId, StringComparison.OrdinalIgnoreCase))
                        {
                            pendingJoinSession = fresh;
                            updatedJoin = true;
                        }
                    }

                    if (updatedJoin)
                    {
                        events.Emit(new LanSessionChanged { Snapshot = Snapshot() });
                    }
                }

                localSnapshot = SetupSnapshotBuilder.Build(setup);
                localKeys = LanSessionRules.IdentityKeys(localSnapshot);
            }

            return LanSessionRules.Check(remote, local, localKeys, Globals.Version, localSnapshot);
        }

        private static LanSessionInfo? TryRefreshHostUnicast(LanSessionInfo remote)
        {
            if (string.IsNullOrWhiteSpace(remote.SessionId) ||
                !IPAddress.TryParse(remote.IpAddress, out IPAddress? hostIp) ||
                hostIp.Equals(IPAddress.Any))
            {
                return null;
            }

            try
            {
                byte[] probe = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new LanEnvelope
                {
                    Action = "discover",
                    TimestampUtcTicks = DateTime.UtcNow.Ticks,
                }));

                using (UdpClient client = new UdpClient(0))
                {
                    client.Client.ReceiveTimeout = 300;
                    client.Send(probe, probe.Length, new IPEndPoint(hostIp, Port));

                    DateTime deadline = DateTime.UtcNow.AddMilliseconds(300);
                    while (DateTime.UtcNow < deadline)
                    {
                        IPEndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                        byte[] data = client.Receive(ref ep);
                        LanEnvelope? env = JsonConvert.DeserializeObject<LanEnvelope>(Encoding.UTF8.GetString(data));
                        if (env?.Kind == "nucleus-lan-session" &&
                            env.Protocol == 1 &&
                            env.Action == "announce" &&
                            env.Session != null &&
                            string.Equals(env.Session.SessionId, remote.SessionId, StringComparison.OrdinalIgnoreCase))
                        {
                            string sourceIp = ep.Address != null && !ep.Address.Equals(IPAddress.Any)
                                ? ep.Address.ToString()
                                : remote.IpAddress;
                            env.Session.IpAddress = sourceIp;
                            return env.Session;
                        }
                    }
                }
            }
            catch
            {
            }

            return null;
        }

        public LanDiscoverySnapshot StartJoin(LanCheckRequest request)
        {
            LanSessionInfo remote = request?.Session ?? new LanSessionInfo();
            if (string.IsNullOrWhiteSpace(remote.SessionId) || string.IsNullOrWhiteSpace(remote.GameId))
            {
                throw new BridgeException(BridgeErrorKind.InvalidParams, "SessionId and GameId are required.");
            }

            lock (gate)
            {
                pendingJoinSession = remote;
                joinSetupWasOpened = setup.IsOpen && string.Equals(setup.Game?.GameGuid, remote.GameId, StringComparison.OrdinalIgnoreCase);
            }

            events.Emit(new LanSessionChanged { Snapshot = Snapshot() });
            return Snapshot();
        }

        public LanDiscoverySnapshot StopJoin()
        {
            bool changed;
            lock (gate)
            {
                changed = pendingJoinSession != null;
                pendingJoinSession = null;
                joinSetupWasOpened = false;
                activeJoinPeerId = null;
            }

            if (changed)
            {
                events.Emit(new LanSessionChanged { Snapshot = Snapshot() });
            }

            return Snapshot();
        }

        public List<LanIdentityConflict> GetActiveJoinConflicts(SetupSnapshot snapshot)
        {
            LanSessionInfo? targetHost;
            lock (gate)
            {
                targetHost = pendingJoinSession;
            }

            if (targetHost == null || !string.Equals(targetHost.GameId, snapshot.GameId, StringComparison.OrdinalIgnoreCase))
            {
                return new List<LanIdentityConflict>();
            }

            return LanSessionRules.FindConflicts(targetHost, snapshot);
        }

        /// <summary>Called on UI thread when a game session starts: locks host keys if broadcasting, or starts join heartbeat to the host.</summary>
        public void OnSessionStarted(SetupSnapshot snapshot)
        {
            List<string> keys = LanSessionRules.IdentityKeys(snapshot);
            List<string> nicknames = LanSessionRules.PlayerNicknames(snapshot);
            LanSessionInfo? targetHost = null;
            string? peerId = null;
            CancellationTokenSource? oldHeartbeat = null;
            CancellationTokenSource? newHeartbeat = null;

            lock (gate)
            {
                if (broadcastSession != null && string.Equals(broadcastSession.GameId, snapshot.GameId, StringComparison.OrdinalIgnoreCase))
                {
                    liveHostKeys = keys;
                    liveHostNicknames = nicknames;
                    hostKeysLockedForSession = true;
                }

                if (pendingJoinSession != null && string.Equals(pendingJoinSession.GameId, snapshot.GameId, StringComparison.OrdinalIgnoreCase))
                {
                    targetHost = pendingJoinSession;
                    activeJoinPeerId = Guid.NewGuid().ToString("N");
                    peerId = activeJoinPeerId;
                    oldHeartbeat = joinHeartbeatCancellation;
                    newHeartbeat = new CancellationTokenSource();
                    joinHeartbeatCancellation = newHeartbeat;
                }
            }

            if (oldHeartbeat != null)
            {
                try { oldHeartbeat.Cancel(); } catch (ObjectDisposedException) { }
            }

            if (targetHost != null && peerId != null && newHeartbeat != null)
            {
                CancellationTokenSource hbCts = newHeartbeat;
                CancellationToken token = hbCts.Token;
                _ = Task.Run(() => JoinHeartbeatLoop(targetHost, peerId, keys, nicknames, token), token)
                    .ContinueWith(_ => { try { hbCts.Dispose(); } catch { } }, TaskScheduler.Default);
            }
        }

        /// <summary>Called when the game session ends on this PC: stops host broadcast or notifies the joined host of departure.</summary>
        public void OnSessionEnded()
        {
            LanSessionInfo? targetHost;
            string? peerId;
            CancellationTokenSource? heartbeat;

            lock (gate)
            {
                targetHost = pendingJoinSession;
                peerId = activeJoinPeerId;
                heartbeat = joinHeartbeatCancellation;
                pendingJoinSession = null;
                joinSetupWasOpened = false;
                activeJoinPeerId = null;
                joinHeartbeatCancellation = null;
            }

            if (heartbeat != null)
            {
                try { heartbeat.Cancel(); } catch (ObjectDisposedException) { }
            }

            if (targetHost != null && peerId != null)
            {
                _ = Task.Run(() =>
                {
                    SendPeerPacket("leave", targetHost, peerId, new List<string>(), new List<string>());
                    Thread.Sleep(150);
                    SendPeerPacket("leave", targetHost, peerId, new List<string>(), new List<string>());
                });
            }

            StopBroadcast();
        }

        private void RefreshLiveHostKeysOnUiThread()
        {
            string? gameId;
            lock (gate)
            {
                if (broadcastSession == null || hostKeysLockedForSession)
                {
                    return;
                }

                gameId = broadcastSession.GameId;
            }

            if (!setup.IsOpen || !string.Equals(setup.Game?.GameGuid, gameId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            SetupSnapshot snap = SetupSnapshotBuilder.Build(setup);
            List<string> freshKeys = LanSessionRules.IdentityKeys(snap);
            List<string> freshNicknames = LanSessionRules.PlayerNicknames(snap);
            lock (gate)
            {
                if (broadcastSession != null && !hostKeysLockedForSession)
                {
                    liveHostKeys = freshKeys;
                    liveHostNicknames = freshNicknames;
                }
            }
        }

        private LanSessionInfo? BuildLiveBroadcastSession()
        {
            DateTime now = DateTime.UtcNow;
            LanSessionInfo? baseSession;
            List<string> combinedKeys;
            List<string> combinedNicknames;

            lock (gate)
            {
                if (broadcastSession == null)
                {
                    return null;
                }

                baseSession = broadcastSession;

                // Prune peers whose heartbeat expired (e.g. client crashed without sending leave).
                List<string> expired = joinedPeers
                    .Where(kv => now - kv.Value.LastSeenUtc > PeerTtl)
                    .Select(kv => kv.Key)
                    .ToList();
                foreach (string key in expired)
                {
                    joinedPeers.Remove(key);
                }

                combinedKeys = liveHostKeys
                    .Concat(joinedPeers.Values.SelectMany(p => p.Keys))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                combinedNicknames = liveHostNicknames
                    .Concat(joinedPeers.Values.SelectMany(p => p.Nicknames))
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .ToList();
            }

            return new LanSessionInfo
            {
                SessionId = baseSession.SessionId,
                MachineName = baseSession.MachineName,
                IpAddress = baseSession.IpAddress,
                GameId = baseSession.GameId,
                GameName = baseSession.GameName,
                NucleusVersion = baseSession.NucleusVersion,
                HandlerVersion = baseSession.HandlerVersion,
                PlayerNicknames = combinedNicknames,
                IdentityKeys = combinedKeys,
            };
        }

        private void BroadcastLoop(LanSessionInfo initialSession, CancellationToken cancellationToken)
        {
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    bool shouldRefresh;
                    lock (gate)
                    {
                        shouldRefresh = broadcastSession != null && !hostKeysLockedForSession;
                    }

                    if (shouldRefresh)
                    {
                        setup.Post(RefreshLiveHostKeysOnUiThread);
                    }

                    LanSessionInfo current = BuildLiveBroadcastSession() ?? initialSession;
                    byte[] bytes = BuildAnnounceBytes(current);
                    SendToAllBroadcastTargets(bytes);

                    cancellationToken.WaitHandle.WaitOne(BeaconPeriod);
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
                                    receiver.Send(reply, reply.Length, remoteEndpoint);
                                }
                            }
                            else if (envelope.Action == "join" &&
                                     string.Equals(envelope.TargetSessionId, hostSessionId, StringComparison.OrdinalIgnoreCase) &&
                                     !string.IsNullOrWhiteSpace(envelope.PeerSessionId))
                            {
                                bool changed;
                                List<string> keys = (envelope.IdentityKeys ?? new List<string>()).ToList();
                                List<string> nicknames = (envelope.PlayerNicknames ?? new List<string>()).ToList();
                                lock (gate)
                                {
                                    changed = !joinedPeers.TryGetValue(envelope.PeerSessionId!, out JoinedPeer? existing) ||
                                              !existing.Keys.SequenceEqual(keys, StringComparer.OrdinalIgnoreCase);
                                    joinedPeers[envelope.PeerSessionId!] = new JoinedPeer
                                    {
                                        Keys = keys,
                                        Nicknames = nicknames,
                                        LastSeenUtc = DateTime.UtcNow,
                                    };
                                }

                                if (changed)
                                {
                                    events.Emit(new LanSessionChanged { Snapshot = Snapshot() });
                                }
                            }
                            else if (envelope.Action == "leave" &&
                                     string.Equals(envelope.TargetSessionId, hostSessionId, StringComparison.OrdinalIgnoreCase) &&
                                     !string.IsNullOrWhiteSpace(envelope.PeerSessionId))
                            {
                                bool removed;
                                lock (gate)
                                {
                                    removed = joinedPeers.Remove(envelope.PeerSessionId!);
                                }

                                if (removed)
                                {
                                    events.Emit(new LanSessionChanged { Snapshot = Snapshot() });
                                }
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

        private static void JoinHeartbeatLoop(LanSessionInfo targetHost, string peerId, List<string> keys, List<string> nicknames, CancellationToken cancellationToken)
        {
            try
            {
                SendPeerPacket("join", targetHost, peerId, keys, nicknames);
                if (cancellationToken.WaitHandle.WaitOne(250))
                {
                    return;
                }

                SendPeerPacket("join", targetHost, peerId, keys, nicknames);

                while (!cancellationToken.WaitHandle.WaitOne(JoinHeartbeatPeriod))
                {
                    SendPeerPacket("join", targetHost, peerId, keys, nicknames);
                }
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                ServiceLog.Warn("lan: join heartbeat failed", ex);
            }
        }

        private static byte[] BuildAnnounceBytes(LanSessionInfo session) =>
            Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new LanEnvelope
            {
                Action = "announce",
                Session = session,
                TimestampUtcTicks = DateTime.UtcNow.Ticks,
            }));

        private static void SendPeerPacket(string action, LanSessionInfo targetHost, string peerId, List<string> keys, List<string> nicknames)
        {
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new LanEnvelope
                {
                    Action = action,
                    TargetSessionId = targetHost.SessionId,
                    PeerSessionId = peerId,
                    IdentityKeys = keys,
                    PlayerNicknames = nicknames,
                    TimestampUtcTicks = DateTime.UtcNow.Ticks,
                }));

                if (IPAddress.TryParse(targetHost.IpAddress, out IPAddress? hostIp) && !IPAddress.IsLoopback(hostIp) && !hostIp.Equals(IPAddress.Any))
                {
                    try
                    {
                        using (UdpClient unicast = new UdpClient())
                        {
                            unicast.Send(bytes, bytes.Length, new IPEndPoint(hostIp, Port));
                        }
                    }
                    catch (SocketException)
                    {
                    }
                }

                SendToAllBroadcastTargets(bytes);
            }
            catch (Exception ex)
            {
                ServiceLog.Warn($"lan: failed to send {action} packet", ex);
            }
        }

        private static List<LanSessionInfo> DiscoverBlocking(CancellationToken cancellationToken)
        {
            DateTime deadline = DateTime.UtcNow + DiscoveryWindow;
            Dictionary<string, LanSessionInfo> sessions = new Dictionary<string, LanSessionInfo>(StringComparer.OrdinalIgnoreCase);
            object sessionsLock = new object();

            void TryAccept(byte[] bytes, IPEndPoint endpoint)
            {
                try
                {
                    LanEnvelope? envelope = JsonConvert.DeserializeObject<LanEnvelope>(Encoding.UTF8.GetString(bytes));
                    LanSessionInfo? session = envelope?.Kind == "nucleus-lan-session" && envelope.Protocol == 1 && envelope.Action == "announce"
                        ? envelope.Session
                        : null;
                    if (session == null || string.IsNullOrWhiteSpace(session.SessionId))
                    {
                        return;
                    }

                    string sourceIp = endpoint.Address != null && !endpoint.Address.Equals(IPAddress.Any)
                        ? endpoint.Address.ToString()
                        : "";
                    session.IpAddress = !string.IsNullOrWhiteSpace(sourceIp) ? sourceIp : session.IpAddress;

                    lock (sessionsLock)
                    {
                        sessions[session.SessionId] = session;
                    }
                }
                catch (JsonException)
                {
                }
                catch (FormatException)
                {
                }
            }

            byte[] probeBytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new LanEnvelope
            {
                Action = "discover",
                TimestampUtcTicks = DateTime.UtcNow.Ticks,
            }));

            List<UdpClient> probeClients = new List<UdpClient>();
            try
            {
                foreach ((IPAddress? localIp, IPEndPoint target) in BroadcastTargets())
                {
                    try
                    {
                        UdpClient probe = localIp != null ? new UdpClient(new IPEndPoint(localIp, 0)) : new UdpClient(0);
                        probe.EnableBroadcast = true;
                        probe.Client.ReceiveTimeout = 100;
                        probe.Send(probeBytes, probeBytes.Length, target);
                        probeClients.Add(probe);
                    }
                    catch (SocketException)
                    {
                    }
                }

                using (UdpClient broadcastReceiver = new UdpClient())
                {
                    broadcastReceiver.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    broadcastReceiver.Client.Bind(new IPEndPoint(IPAddress.Any, Port));
                    broadcastReceiver.Client.ReceiveTimeout = 100;

                    while (!cancellationToken.IsCancellationRequested && DateTime.UtcNow < deadline)
                    {
                        foreach (UdpClient probe in probeClients)
                        {
                            while (probe.Available > 0)
                            {
                                try
                                {
                                    IPEndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                                    byte[] data = probe.Receive(ref ep);
                                    TryAccept(data, ep);
                                }
                                catch (SocketException)
                                {
                                    break;
                                }
                            }
                        }

                        try
                        {
                            IPEndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                            byte[] data = broadcastReceiver.Receive(ref ep);
                            TryAccept(data, ep);
                        }
                        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut)
                        {
                        }
                    }
                }
            }
            finally
            {
                foreach (UdpClient probe in probeClients)
                {
                    try
                    {
                        probe.Dispose();
                    }
                    catch
                    {
                    }
                }
            }

            lock (sessionsLock)
            {
                return sessions.Values.OrderBy(s => s.MachineName).ThenBy(s => s.GameName).ToList();
            }
        }

        private static void SendToAllBroadcastTargets(byte[] bytes)
        {
            foreach ((IPAddress? localIp, IPEndPoint target) in BroadcastTargets())
            {
                try
                {
                    using (UdpClient client = localIp != null ? new UdpClient(new IPEndPoint(localIp, 0)) : new UdpClient())
                    {
                        client.EnableBroadcast = true;
                        client.Send(bytes, bytes.Length, target);
                    }
                }
                catch (SocketException)
                {
                }
            }
        }

        private static List<(IPAddress? LocalIp, IPEndPoint Target)> BroadcastTargets()
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<(IPAddress? LocalIp, IPEndPoint Target)> targets = new List<(IPAddress? LocalIp, IPEndPoint Target)>();

            void AddTarget(IPAddress? localIp, IPAddress dest)
            {
                string key = $"{localIp?.ToString() ?? "*"}->{dest}";
                if (seen.Add(key))
                {
                    targets.Add((localIp, new IPEndPoint(dest, Port)));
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
                            AddTarget(unicast.Address, new IPAddress(broadcastBytes));
                        }

                        AddTarget(unicast.Address, IPAddress.Broadcast);
                    }
                }
            }
            catch
            {
            }

            if (targets.Count == 0)
            {
                AddTarget(null, IPAddress.Broadcast);
            }

            return targets;
        }

        private LanDiscoverySnapshot Snapshot()
        {
            LanBroadcastState broadcast = BroadcastState();
            LanSessionInfo? joining;
            List<LanSessionInfo> sessionsCopy;
            lock (gate)
            {
                joining = pendingJoinSession;
                sessionsCopy = discovered.ToList();
            }

            return new LanDiscoverySnapshot
            {
                Broadcast = broadcast,
                JoiningSession = joining,
                Sessions = sessionsCopy,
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
                bool clearedJoin = false;
                lock (gate)
                {
                    if (pendingJoinSession != null && joinSetupWasOpened)
                    {
                        pendingJoinSession = null;
                        joinSetupWasOpened = false;
                        activeJoinPeerId = null;
                        clearedJoin = true;
                    }
                }

                if (clearedJoin)
                {
                    events.Emit(new LanSessionChanged { Snapshot = Snapshot() });
                }
            }
            else if (setup.IsOpen)
            {
                bool changed = false;
                lock (gate)
                {
                    if (pendingJoinSession != null)
                    {
                        if (string.Equals(pendingJoinSession.GameId, setup.Game?.GameGuid, StringComparison.OrdinalIgnoreCase))
                        {
                            joinSetupWasOpened = true;
                        }
                        else
                        {
                            pendingJoinSession = null;
                            joinSetupWasOpened = false;
                            activeJoinPeerId = null;
                            changed = true;
                        }
                    }
                }

                if (changed)
                {
                    events.Emit(new LanSessionChanged { Snapshot = Snapshot() });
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
            OnSessionEnded();
        }

        private sealed class JoinedPeer
        {
            public List<string> Keys { get; set; } = new List<string>();
            public List<string> Nicknames { get; set; } = new List<string>();
            public DateTime LastSeenUtc { get; set; }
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
            public List<string>? PlayerNicknames { get; set; }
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
                PlayerNicknames = LanSessionRules.PlayerNicknames(snapshot),
                IdentityKeys = LanSessionRules.IdentityKeys(snapshot),
            };
        }
    }
}
