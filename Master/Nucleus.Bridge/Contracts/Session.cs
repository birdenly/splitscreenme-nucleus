using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Nucleus.Bridge.Contracts
{
    /// <summary>The play session: launch, live state, stop.</summary>
    [BridgeService("session")]
    public interface ISessionService
    {
        /// <summary>Current session state.</summary>
        SessionSnapshot Get();

        /// <summary>Starts the session with the current setup. Requires <see cref="SetupFlow.CanPlay"/>; throws <c>conflict</c> otherwise or when a session is running.</summary>
        SessionSnapshot Play();

        /// <summary>Stops the session and closes every instance. Throws <c>conflict</c> while inputs are locked (unlock them first with the hotkey).</summary>
        SessionSnapshot Stop();

        /// <summary>Runs a session action, the same as its hotkey. Throws <c>conflict</c> when no session is running or the action doesn't apply (see <see cref="SessionSnapshot.Actions"/>).</summary>
        SessionSnapshot RunAction(SessionActionRequest request);

        /// <summary>Log lines of the current or last session.</summary>
        List<SessionLogEntry> GetLog();

        /// <summary>
        /// Starts the copy of one player again (closing its game first if it still runs), like Nucleus does by itself for
        /// a copy that crashed. Throws <c>conflict</c> with a <c>reason</c>: <c>noSession</c> (no session runs),
        /// <c>notReady</c> (the copies are still being started and placed), <c>busy</c> (another copy is being started
        /// again), <c>notSupported</c> (the handler can't restart its copies); <c>notFound</c> (reason
        /// <c>unknownPlayer</c>) when the player has no copy. See <see cref="SessionSnapshot.RestartRefusal"/>.
        /// </summary>
        Task<SessionSnapshot> RestartInstance(RestartInstanceRequest request);

        /// <summary>Starts a SplitCalculator capacity simulation on the given game and grid layout.</summary>
        SessionSnapshot StartSplitTest(StartSplitTestRequest request);

        /// <summary>Records the current instance metrics and launches the next instance in the SplitCalculator test.</summary>
        SessionSnapshot ContinueSplitTest();

        /// <summary>Finishes the SplitCalculator test, computes the summary, and stops launching more instances.</summary>
        SessionSnapshot FinishSplitTest();

        /// <summary>Returns the current audio state (mute, volume, output device, and available outputs) for a running instance.</summary>
        InstanceAudioState GetInstanceAudio(InstanceAudioRequest request);

        /// <summary>Updates mute, volume (0-100), and/or output device for a running instance by its PID.</summary>
        InstanceAudioState SetInstanceAudio(SetInstanceAudioRequest request);

        /// <summary>Toggles the Nucleus Quick Menu mode during a running session (drops/restores game windows and brings Nucleus to focus for full gamepad control).</summary>
        SessionSnapshot ToggleQuickMenu();
    }

    /// <summary>Lightweight live CPU, RAM, and GPU telemetry sampled during a running session.</summary>
    public sealed class SessionTelemetry
    {
        /// <summary>Total CPU usage percentage (0 to 100).</summary>
        public int CpuPercent { get; set; }

        /// <summary>Total RAM usage percentage (0 to 100).</summary>
        public int RamPercent { get; set; }

        /// <summary>Total GPU usage percentage (0 to 100), or null when unavailable.</summary>
        public int? GpuPercent { get; set; }
    }

    /// <summary>Parameters of <see cref="ISessionService.GetInstanceAudio"/>.</summary>
    public sealed class InstanceAudioRequest
    {
        /// <summary>Player number of the copy, 1-based.</summary>
        public int PlayerNumber { get; set; }
    }

    /// <summary>Parameters of <see cref="ISessionService.SetInstanceAudio"/>.</summary>
    public sealed class SetInstanceAudioRequest
    {
        /// <summary>Player number of the copy, 1-based.</summary>
        public int PlayerNumber { get; set; }

        /// <summary>Optional mute state override.</summary>
        public bool? Muted { get; set; }

        /// <summary>Optional volume override (0 to 100).</summary>
        public int? Volume { get; set; }

        /// <summary>Optional audio output device id ("Default" or an active Windows render endpoint id).</summary>
        public string? OutputDeviceId { get; set; }
    }

    /// <summary>Live audio state and available output devices for a running instance.</summary>
    public sealed class InstanceAudioState
    {
        /// <summary>Player number of the copy, 1-based.</summary>
        public int PlayerNumber { get; set; }

        /// <summary>Process id of the running instance.</summary>
        public int ProcessId { get; set; }

        /// <summary>Whether the instance is currently muted.</summary>
        public bool Muted { get; set; }

        /// <summary>Current volume percentage (0 to 100).</summary>
        public int Volume { get; set; } = 100;

        /// <summary>Selected audio output device id ("Default" or endpoint id).</summary>
        public string OutputDeviceId { get; set; } = "Default";

        /// <summary>True when at least one active Windows audio session was found for this process.</summary>
        public bool HasAudioSession { get; set; }

        /// <summary>Available active audio output devices ("Default" followed by Windows render endpoints).</summary>
        public List<SettingChoice> Outputs { get; set; } = new List<SettingChoice>();
    }

    /// <summary>Parameters of <see cref="ISessionService.StartSplitTest"/>.</summary>
    public sealed class StartSplitTestRequest
    {
        /// <summary>Game id to test.</summary>
        public string GameId { get; set; } = "";

        /// <summary>Monitor index (<see cref="SetupScreen.Index"/>).</summary>
        public int ScreenIndex { get; set; }

        /// <summary>Target split layout (e.g. FourPlayers for 2x2, SixteenPlayers for 4x4).</summary>
        public ScreenLayout Layout { get; set; }

        /// <summary>Optional custom instance count (e.g. 5 on a 2x3 grid leaves 1 slot empty).</summary>
        public int? InstanceCount { get; set; }

        /// <summary>Selected device ids (controller and/or K/M) cloned to control all test instances.</summary>
        public List<string> DeviceIds { get; set; } = new List<string>();
    }

    /// <summary>Parameters of <see cref="ISessionService.RestartInstance"/>.</summary>
    public sealed class RestartInstanceRequest
    {
        /// <summary>Player number of the copy, 1-based (<see cref="SessionInstance.PlayerNumber"/>).</summary>
        public int PlayerNumber { get; set; }
    }

    /// <summary>An action available during a session, also bound to a hotkey.</summary>
    public enum SessionAction
    {
        /// <summary>Keeps the game windows above other windows, or stops doing so.</summary>
        ToggleTopmost,
        /// <summary>Gives focus back to the game windows.</summary>
        SetFocus,
        /// <summary>Puts every game window back in its area.</summary>
        ResetWindows,
        /// <summary>Cutscenes mode: shows one window full size, or goes back to the split.</summary>
        CutscenesMode,
        /// <summary>Switches to the next layout.</summary>
        SwitchLayout,
        /// <summary>Shows or hides the shortcuts reminder.</summary>
        ToggleShortcutsReminder,
        /// <summary>Brings the next window to the front in the merged window.</summary>
        SwitchMergerForeground,
        /// <summary>Locks or unlocks keyboards and mice to the game windows.</summary>
        ToggleLockInputs,
    }

    /// <summary>An action and how to trigger it.</summary>
    public sealed class SessionActionInfo
    {
        /// <summary>Action.</summary>
        public SessionAction Action { get; set; }

        /// <summary>Label.</summary>
        public string Label { get; set; } = "";

        /// <summary>Keyboard hotkey, for example "Ctrl+T".</summary>
        public string? Hotkey { get; set; }

        /// <summary>Whether it applies to this session.</summary>
        public bool Available { get; set; }
    }

    /// <summary>Parameters of <see cref="ISessionService.RunAction"/>.</summary>
    public sealed class SessionActionRequest
    {
        /// <summary>Action to run.</summary>
        public SessionAction Action { get; set; }
    }

    /// <summary>Severity of a session log line.</summary>
    public enum SessionLogLevel
    {
        /// <summary>Progress.</summary>
        Info,
        /// <summary>A step succeeded.</summary>
        Success,
        /// <summary>Something unexpected.</summary>
        Warning,
        /// <summary>A failure.</summary>
        Error,
    }

    /// <summary>One line of the session log.</summary>
    public sealed class SessionLogEntry
    {
        /// <summary>Sequence number, increasing within the app's lifetime.</summary>
        public long Seq { get; set; }

        /// <summary>When (UTC).</summary>
        public DateTime At { get; set; }

        /// <summary>Severity.</summary>
        public SessionLogLevel Level { get; set; }

        /// <summary>Player the line is about, when it is about one.</summary>
        public int? PlayerNumber { get; set; }

        /// <summary>Text.</summary>
        public string Text { get; set; } = "";
    }

    /// <summary>New session log lines.</summary>
    [BridgeEvent("session.log")]
    public sealed class SessionLogAppended
    {
        /// <summary>New lines, oldest first.</summary>
        public List<SessionLogEntry> Entries { get; set; } = new List<SessionLogEntry>();
    }

    /// <summary>Lifecycle of the session.</summary>
    public enum SessionState
    {
        /// <summary>No game selected.</summary>
        Idle,
        /// <summary>A setup is open, nothing running.</summary>
        Setup,
        /// <summary>Instances are being started and placed.</summary>
        Launching,
        /// <summary>Every instance is running.</summary>
        Running,
        /// <summary>Instances are being closed and the setup restored.</summary>
        Ending,
    }

    /// <summary>Load severity derived from average CPU/RAM/GPU usage.</summary>
    public enum SplitLoadLevel
    {
        /// <summary>Average usage below 85%.</summary>
        Normal,
        /// <summary>Average usage at or above 85% and below 95%.</summary>
        Warning,
        /// <summary>Average usage at or above 95%.</summary>
        Danger,
    }

    /// <summary>Lifecycle phase of an interactive SplitCalculator capacity simulation.</summary>
    public enum SplitTestPhase
    {
        /// <summary>No test running.</summary>
        Idle,
        /// <summary>Launching the next instance.</summary>
        Launching,
        /// <summary>Waiting for the user to inspect metrics and launch the next instance or finish.</summary>
        WaitingForNext,
        /// <summary>Test finished; summary available.</summary>
        Finished,
    }

    /// <summary>Metrics recorded for one instance count during a SplitCalculator test.</summary>
    public sealed class SplitTestSample
    {
        /// <summary>Number of running instances when this sample was taken.</summary>
        public int InstanceCount { get; set; }

        /// <summary>System CPU usage (%).</summary>
        public double CpuPercent { get; set; }

        /// <summary>System RAM usage (%).</summary>
        public double RamPercent { get; set; }

        /// <summary>System GPU usage (%), if available.</summary>
        public double? GpuPercent { get; set; }

        /// <summary>CPU percentage point change compared to the previous instance.</summary>
        public double? CpuDelta { get; set; }

        /// <summary>RAM percentage point change compared to the previous instance.</summary>
        public double? RamDelta { get; set; }

        /// <summary>GPU percentage point change compared to the previous instance.</summary>
        public double? GpuDelta { get; set; }
    }

    /// <summary>Summary computed at the end of a SplitCalculator test.</summary>
    public sealed class SplitTestSummary
    {
        /// <summary>Estimated safe instance count (instances staying below 95% load).</summary>
        public int SafeInstances { get; set; }

        /// <summary>Total instances tested.</summary>
        public int TestedInstances { get; set; }

        /// <summary>Average CPU % increase per added instance.</summary>
        public double AvgCpuDelta { get; set; }

        /// <summary>Average RAM % increase per added instance.</summary>
        public double AvgRamDelta { get; set; }

        /// <summary>Average GPU % increase per added instance, if available.</summary>
        public double? AvgGpuDelta { get; set; }
    }

    /// <summary>Live SplitCalculator interactive simulation state.</summary>
    public sealed class SplitTestSnapshot
    {
        /// <summary>Current phase of the simulation.</summary>
        public SplitTestPhase Phase { get; set; }

        /// <summary>Target layout grid.</summary>
        public ScreenLayout Layout { get; set; }

        /// <summary>Maximum slots in the selected layout.</summary>
        public int MaxSlots { get; set; }

        /// <summary>Number of instances launched so far.</summary>
        public int CurrentInstance { get; set; }

        /// <summary>Live system CPU usage (%).</summary>
        public double LiveCpuPercent { get; set; }

        /// <summary>Live system RAM usage (%).</summary>
        public double LiveRamPercent { get; set; }

        /// <summary>Live system GPU usage (%), if available.</summary>
        public double? LiveGpuPercent { get; set; }

        /// <summary>Live CPU delta vs previous instance.</summary>
        public double? LiveCpuDelta { get; set; }

        /// <summary>Live RAM delta vs previous instance.</summary>
        public double? LiveRamDelta { get; set; }

        /// <summary>Live GPU delta vs previous instance.</summary>
        public double? LiveGpuDelta { get; set; }

        /// <summary>True when average CPU, RAM, or GPU is at or above 95%.</summary>
        public bool HighLoadWarning { get; set; }

        /// <summary>Average load severity: Normal (&lt;85%), Warning (85%-94.9%), or Danger (&gt;=95%).</summary>
        public SplitLoadLevel LoadLevel { get; set; }

        /// <summary>Recorded samples per instance count.</summary>
        public List<SplitTestSample> History { get; set; } = new List<SplitTestSample>();

        /// <summary>Final summary once <see cref="Phase"/> is <see cref="SplitTestPhase.Finished"/>.</summary>
        public SplitTestSummary? Summary { get; set; }
    }

    /// <summary>Progress of one game instance.</summary>
    public enum InstanceStage
    {
        /// <summary>Not started yet.</summary>
        Waiting,
        /// <summary>Process started, window not ready.</summary>
        Starting,
        /// <summary>Window found and placed, input bound.</summary>
        Ready,
        /// <summary>Process exited: closed, or crashed (<see cref="SessionInstance.Crashed"/>).</summary>
        Exited,
        /// <summary>Nucleus is starting this copy again (it crashed, or a restart was asked for): launch, hooks, window.</summary>
        Restarting,
    }

    /// <summary>One game instance in the session.</summary>
    public sealed class SessionInstance
    {
        /// <summary>Player number, 1-based.</summary>
        public int PlayerNumber { get; set; }

        /// <summary>Nickname, when known.</summary>
        public string? Nickname { get; set; }

        /// <summary>Monitor index.</summary>
        public int ScreenIndex { get; set; }

        /// <summary>Area of the game window.</summary>
        public Rect Bounds { get; set; } = new Rect();

        /// <summary>Kinds of the devices driving this instance.</summary>
        public List<DeviceKind> Devices { get; set; } = new List<DeviceKind>();

        /// <summary>Progress.</summary>
        public InstanceStage Stage { get; set; }

        /// <summary>Process id, once started.</summary>
        public int? ProcessId { get; set; }

        /// <summary>
        /// The process ended with an error (its exit code is known and not 0) rather than being closed. Only meaningful
        /// while <see cref="Stage"/> is <see cref="InstanceStage.Exited"/>.
        /// </summary>
        public bool Crashed { get; set; }

        /// <summary>
        /// Nucleus tried to start this copy again and failed (or gave up after 3 automatic restarts within 2 minutes): it
        /// stays closed until a restart is asked for (<see cref="ISessionService.RestartInstance"/>).
        /// </summary>
        public bool RestartFailed { get; set; }

        /// <summary>Whether this instance is currently muted via per-instance audio control.</summary>
        public bool AudioMuted { get; set; }

        /// <summary>Current volume percentage (0 to 100) for this instance.</summary>
        public int AudioVolume { get; set; } = 100;

        /// <summary>Selected audio output device id ("Default" or Windows endpoint id) for this instance.</summary>
        public string AudioOutputId { get; set; } = "Default";
    }

    /// <summary>Everything the session screen shows.</summary>
    public sealed class SessionSnapshot
    {
        /// <summary>Lifecycle state.</summary>
        public SessionState State { get; set; }

        /// <summary>Game of the open setup or running session.</summary>
        public string? GameId { get; set; }

        /// <summary>Display name of that game.</summary>
        public string? GameName { get; set; }

        /// <summary>When the session started (UTC).</summary>
        public DateTime? StartedAt { get; set; }

        /// <summary>Instances, in player order. Empty outside a session.</summary>
        public List<SessionInstance> Instances { get; set; } = new List<SessionInstance>();

        /// <summary>Whether inputs are locked to the game windows (the stop button is refused until they are unlocked).</summary>
        public bool InputsLocked { get; set; }

        /// <summary>
        /// Why a copy can't be started again now, as the <c>reason</c> <see cref="ISessionService.RestartInstance"/> would
        /// refuse with: <c>noSession</c>, <c>notReady</c> (the copies are still being started and placed), <c>busy</c>
        /// (another copy is being started again) or <c>notSupported</c> (the handler can't restart its copies). Absent when
        /// a restart can be asked for.
        /// </summary>
        public string? RestartRefusal { get; set; }

        /// <summary>Last error, for example why the launch failed.</summary>
        public string? Error { get; set; }

        /// <summary>Crash report of the last failed launch (exception, hints, report file), shown with <see cref="Error"/>.</summary>
        public string? ErrorDetails { get; set; }

        /// <summary>Direct FAQ link matching <see cref="Error"/>, when available.</summary>
        public string? ErrorHelpUrl { get; set; }

        /// <summary>Actions and their hotkeys.</summary>
        public List<SessionActionInfo> Actions { get; set; } = new List<SessionActionInfo>();

        /// <summary>Hotkey that stops the session, for example "Ctrl+E".</summary>
        public string? StopHotkey { get; set; }

        /// <summary>Live SplitCalculator simulation state while a capacity test is active.</summary>
        public SplitTestSnapshot? SplitTest { get; set; }

        /// <summary>Key that locks and unlocks inputs, for example "End".</summary>
        public string? LockInputsKey { get; set; }

        /// <summary>Summary of the last session that ended (or failed to start), kept until the next one starts.</summary>
        public SessionSummary? LastSession { get; set; }

        /// <summary>Live lightweight CPU, RAM, and GPU telemetry during a running session.</summary>
        public SessionTelemetry? Telemetry { get; set; }

        /// <summary>True while the Quick Menu (couch/gamepad overlay mode) is active for this session.</summary>
        public bool QuickMenuOpen { get; set; }
    }

    /// <summary>How a finished session went: what the session screen shows once it ends.</summary>
    public sealed class SessionSummary
    {
        /// <summary>Game id.</summary>
        public string GameId { get; set; } = "";

        /// <summary>Display name of the game.</summary>
        public string GameName { get; set; } = "";

        /// <summary>When Play was pressed (UTC).</summary>
        public DateTime StartedAt { get; set; }

        /// <summary>When the session ended (UTC).</summary>
        public DateTime EndedAt { get; set; }

        /// <summary>Whether every copy was started and placed (the session reached <see cref="SessionState.Running"/>).</summary>
        public bool Launched { get; set; }

        /// <summary>Players, in player order, with the devices they played with.</summary>
        public List<SessionSummaryPlayer> Players { get; set; } = new List<SessionSummaryPlayer>();

        /// <summary>Why the session failed, when it did (the crash report is <see cref="SessionSnapshot.ErrorDetails"/>).</summary>
        public string? Error { get; set; }

        /// <summary>Error lines of the session log, oldest first, at most 20.</summary>
        public List<SessionLogEntry> Errors { get; set; } = new List<SessionLogEntry>();

        /// <summary>Number of error lines in the session log (<see cref="Errors"/> may hold fewer).</summary>
        public int ErrorCount { get; set; }
    }

    /// <summary>A player of a finished session.</summary>
    public sealed class SessionSummaryPlayer
    {
        /// <summary>Player number, 1-based. The UI colours players by number.</summary>
        public int Number { get; set; }

        /// <summary>Nickname, when known.</summary>
        public string? Nickname { get; set; }

        /// <summary>Monitor index.</summary>
        public int ScreenIndex { get; set; }

        /// <summary>Devices the player played with, guests last.</summary>
        public List<SessionSummaryDevice> Devices { get; set; } = new List<SessionSummaryDevice>();
    }

    /// <summary>A device of a finished session's player.</summary>
    public sealed class SessionSummaryDevice
    {
        /// <summary>Kind of device.</summary>
        public DeviceKind Kind { get; set; }

        /// <summary>Name, as the setup showed it.</summary>
        public string Name { get; set; } = "";

        /// <summary>Whether it was a guest gamepad sharing the player's copy.</summary>
        public bool Guest { get; set; }
    }

    /// <summary>The session state changed.</summary>
    [BridgeEvent("session.changed")]
    public sealed class SessionChanged
    {
        /// <summary>New snapshot.</summary>
        public SessionSnapshot Snapshot { get; set; } = new SessionSnapshot();
    }

    /// <summary>A short message the app shows on screen during a session (mirror of the on-screen display).</summary>
    [BridgeEvent("session.notice")]
    public sealed class SessionNotice
    {
        /// <summary>Message text.</summary>
        public string Text { get; set; } = "";

        /// <summary>How long it is shown.</summary>
        public int DurationMs { get; set; }
    }
}
