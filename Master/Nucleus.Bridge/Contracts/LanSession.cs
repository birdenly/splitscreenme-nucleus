using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Nucleus.Bridge.Contracts
{
    /// <summary>Opt-in LAN session discovery and conflict checks.</summary>
    [BridgeService("lanSession")]
    public interface ILanSessionService
    {
        /// <summary>Current broadcast state, active join target, and the last discovery result.</summary>
        LanDiscoverySnapshot Get();

        /// <summary>List active sessions visible on the local IPv4 LAN.</summary>
        Task<LanDiscoverySnapshot> Discover(CancellationToken cancellationToken);

        /// <summary>Starts advertising the currently open setup.</summary>
        LanBroadcastState StartBroadcast();

        /// <summary>Stops advertising the current setup.</summary>
        LanBroadcastState StopBroadcast();

        /// <summary>Checks a discovered session against this installation and open setup.</summary>
        LanCheckResult Check(LanCheckRequest request);

        /// <summary>Marks this installation as joining the selected LAN session when configuring/launching.</summary>
        LanDiscoverySnapshot StartJoin(LanCheckRequest request);

        /// <summary>Clears the active LAN join target.</summary>
        LanDiscoverySnapshot StopJoin();
    }

    /// <summary>LAN discovery or broadcast state changed.</summary>
    [BridgeEvent("lanSession.changed", Invalidates = new[] { "lanSession.get" })]
    public sealed class LanSessionChanged
    {
        /// <summary>New host-owned LAN snapshot.</summary>
        public LanDiscoverySnapshot Snapshot { get; set; } = new LanDiscoverySnapshot();
    }

    /// <summary>LAN sessions returned by discovery and the local broadcast state.</summary>
    public sealed class LanDiscoverySnapshot
    {
        /// <summary>Whether this installation is advertising.</summary>
        public LanBroadcastState Broadcast { get; set; } = new LanBroadcastState();
        /// <summary>Remote LAN session this installation is currently joining, if any.</summary>
        public LanSessionInfo? JoiningSession { get; set; }
        /// <summary>Deduplicated sessions visible during the last discovery.</summary>
        public List<LanSessionInfo> Sessions { get; set; } = new List<LanSessionInfo>();
    }

    /// <summary>State of this installation's opt-in advertisement.</summary>
    public sealed class LanBroadcastState
    {
        /// <summary>True while the periodic beacon is active.</summary>
        public bool Enabled { get; set; }
        /// <summary>The advertised session, when enabled.</summary>
        public LanSessionInfo? Session { get; set; }
    }

    /// <summary>Information intentionally safe to show to another PC on the same LAN.</summary>
    public sealed class LanSessionInfo
    {
        /// <summary>Stable identifier for one broadcast lifetime.</summary>
        public string SessionId { get; set; } = "";
        /// <summary>Host machine name.</summary>
        public string MachineName { get; set; } = "";
        /// <summary>Host IPv4 address.</summary>
        public string IpAddress { get; set; } = "";
        /// <summary>Handler/game GUID.</summary>
        public string GameId { get; set; } = "";
        /// <summary>Display name of the game.</summary>
        public string GameName { get; set; } = "";
        /// <summary>Nucleus product version.</summary>
        public string NucleusVersion { get; set; } = "";
        /// <summary>Handler package version, when known.</summary>
        public int? HandlerVersion { get; set; }
        /// <summary>Display nicknames of the players currently in the host session.</summary>
        public List<string> PlayerNicknames { get; set; } = new List<string>();
        /// <summary>SHA-256 fingerprints; raw IDs never cross the LAN.</summary>
        public List<string> IdentityKeys { get; set; } = new List<string>();
    }

    /// <summary>One local player whose nickname and/or Steam ID collides with the remote LAN session.</summary>
    public sealed class LanIdentityConflict
    {
        /// <summary>1-based local player slot number.</summary>
        public int PlayerNumber { get; set; }
        /// <summary>Current local player nickname.</summary>
        public string Nickname { get; set; } = "";
        /// <summary>Current local player Steam ID.</summary>
        public string SteamId { get; set; } = "";
        /// <summary>Whether the nickname collides with a player in the host session.</summary>
        public bool NicknameConflict { get; set; }
        /// <summary>Whether the Steam ID collides with a player in the host session.</summary>
        public bool SteamIdConflict { get; set; }
    }

    /// <summary>Selected remote session to validate.</summary>
    public sealed class LanCheckRequest
    {
        /// <summary>Remote session data returned by discovery.</summary>
        public LanSessionInfo Session { get; set; } = new LanSessionInfo();
    }

    /// <summary>Local validation result for a remote session.</summary>
    public sealed class LanCheckResult
    {
        /// <summary>Whether the handler GUID exists locally.</summary>
        public bool HandlerInstalled { get; set; }
        /// <summary>Installed local handler version, when known.</summary>
        public int? LocalHandlerVersion { get; set; }
        /// <summary>Handler versions match, or null when one side is unknown.</summary>
        public bool? HandlerVersionMatch { get; set; }
        /// <summary>Whether product versions match.</summary>
        public bool NucleusVersionMatch { get; set; }
        /// <summary>Local product version used by the comparison.</summary>
        public string LocalNucleusVersion { get; set; } = "";
        /// <summary>Whether opaque identity fingerprints overlap.</summary>
        public bool IdentityConflict { get; set; }
        /// <summary>Number of overlapping fingerprints.</summary>
        public int ConflictingIdentityCount { get; set; }
        /// <summary>Per-player conflict details when the local setup has players configured.</summary>
        public List<LanIdentityConflict> Conflicts { get; set; } = new List<LanIdentityConflict>();
        /// <summary>Missing handlers block; version mismatches do not.</summary>
        public bool CanContinue { get; set; }
    }
}
