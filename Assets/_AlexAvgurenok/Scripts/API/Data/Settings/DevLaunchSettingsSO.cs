using UnityEngine;
using Unity.Scripting.LifecycleManagement;
using UnityEngine.Serialization;

namespace Avgurenok.API
{
    /// <summary>
    /// Single control panel for debug launches. All dev flags live ONLY here; Bootstrapper, LobbyManager,
    /// LobbyFlowCoordinator and LoadingScreenController reference this asset instead of keeping copies.
    /// In release builds (not Editor, not Development Build) every flag reads as false, so a forgotten
    /// checkbox never ships to players.
    /// </summary>
    [CreateAssetMenu(fileName = "DevLaunchSettings", menuName = "Scriptable Objects/DevLaunchSettings")]
    public partial class DevLaunchSettingsSO : ScriptableObject
    {
        private static bool DevFlagsAllowed => DevBuild.IsEnabled;

        // The web player cannot listen on a socket, so Offline Netcode is always off there (even in
        // Development Build); otherwise a forgotten flag crashes the debug web build on startup.
#if UNITY_WEBGL && !UNITY_EDITOR
        private const bool OFFLINE_NETCODE_SUPPORTED = false;
#else
        private const bool OFFLINE_NETCODE_SUPPORTED = true;
#endif

        private const float MIN_TIME_SCALE = 1f;
        private const float MAX_TIME_SCALE = 32f;

        [Header("Game Start")]
        [Tooltip("Right after entering MainMenu the host creates a session and starts Game, skipping the menu and ready check.")]
        [SerializeField] private bool _immediateStartGameplayScene;
        [Tooltip("When a game ends (train destroyed / last player dead / route completed) a new one starts immediately " +
                 "instead of returning to MainMenu. Only meaningful with Immediate Start Game; without it this flag " +
                 "reads as false. Quitting manually via pause does not continue the loop.")]
        [SerializeField] private bool _infiniteRestart;
        [Tooltip("Game end does not return to MainMenu: the session restarts in place with a NEW seed. Game is not " +
                 "unloaded and network and lobby stay up (same mechanism as CheatManager.Restart.NewSeed). Saves " +
                 "the round trip through the menu.")]
        [SerializeField] private bool _restartInPlaceOnGameEnd;
        [Tooltip("No defeat at all (old behavior): a devoured train or a dead crew does not end the run, nobody is " +
                 "force-killed after the devour, no return to MainMenu. Station deaths are still revived. " +
                 "Toggle live with the cheat restart.defeat.")]
        [SerializeField] private bool _defeatDisabled;

        [Header("Train")]
        [Tooltip("The train boiler never runs dry: the server keeps pressure in the normal range, no coal needed.")]
        [SerializeField] private bool _infiniteTrainFuel;
        [Tooltip("The train starts moving as soon as it spawns, without the key or the start door.")]
        [SerializeField] private bool _autoStartTrain;
        [Tooltip("Test stub: on arriving at a station the train departs immediately, without crew disembarking " +
                 "or the lever. Gates, teleport, cage and world unload/load still run as usual.")]
        [SerializeField] private bool _stationAutoDepart;

        [Header("Gameplay")]
        [Tooltip("Death does not remove you from the session: the screen fades, the player returns to the train " +
                 "(crew cage gather points) and is immune to the hole for a couple of seconds.")]
        [SerializeField] private bool _autoRespawn;
        [Tooltip("Time speed-up for fast generation and gameplay runs. 1 = normal speed. " +
                 "Uses Time.timeScale (train, monster, player, pressure, hole pull) plus GameClock for " +
                 "ServerTime timers (station stop, leg, Persecutor phases). Can be changed live in Play Mode.")]
        [SerializeField, Range(MIN_TIME_SCALE, MAX_TIME_SCALE)] private float _timeScale = 1f;

        [Tooltip("The Scene view camera renders your own character's body (the player camera still does not). " +
                 "Useful for inspecting the model and animations from outside. Editor only.")]
        [SerializeField] private bool _showOwnBodyInSceneView;
        [Tooltip("Hides the whole in-game [HUD] canvas, for clean playtest screenshots. Can be toggled live in Play Mode. " +
                 "WARNING: this is far more than text hints. It also hides every screen effect and status readout on " +
                 "that canvas: stamina, health, threat arcs, loadout doll, focus dot, hold-to-interact ring, prices, " +
                 "money, sighting captions, frost / pain / stun overlays, heat loss screen, dips and the death fade. " +
                 "The logic behind them keeps running; you just do not see it. Menus, pause and the mic icon stay visible.")]
        [SerializeField] private bool _hideHud;
        [Tooltip("No contributor manual sheet is spawned at game start at all (independent of Skip Intro).")]
        [SerializeField] private bool _noIntroManual;

        [Tooltip("The team receives 99,999 units of currency at the start.")]
        [SerializeField] private bool _infiniteMoney;

        [Header("Loading Screen")]
        [Tooltip("Loading fades/holds are scaled by Skip Intro Scale and no manual sheet is forced into the hand at game start.")]
        [FormerlySerializedAs("_skipBriefing"), SerializeField] private bool _skipIntro;
        [Tooltip("Loading screen fade/hold timing multiplier when Skip Intro is on.")]
        [FormerlySerializedAs("_skipBriefingScale"), SerializeField, Range(0.01f, 1f)] private float _skipIntroScale = 0.05f;

        [Header("Reports")]
        [Tooltip("The error reports / statistics notice is not shown in the main menu. A saved answer still applies; " +
                 "a device that never answered counts as consenting for this run (not saved).")]
        [SerializeField] private bool _noAnalyticsNotice;
        [Tooltip("The microphone info notice is not shown in the main menu.")]
        [SerializeField] private bool _noMicNotice;
        [Tooltip("Analytics is hard-off in the Editor Play Mode. With this on it runs there as if the player " +
                 "consented (no notice, nothing saved), to test the analytics service.")]
        [SerializeField] private bool _analyticsInEditor;

        [Header("Offline Netcode")]
        [Tooltip("NGO host on local UnityTransport (127.0.0.1) without Unity Authentication, Relay or Lobby. " +
                 "Only picks the transport: the game starts on its own only with Immediate Start Gameplay Scene; " +
                 "otherwise MainMenu opens and Quick Dispatch (or restart.menu.offline) starts the offline host. " +
                 "Does not work in WebGL: the browser cannot listen on a socket.")]
        [SerializeField] private bool _offlineNetcode;
        [Tooltip("Player name used by the offline host (no Unity Authentication to provide one).")]
        [SerializeField] private string _offlineNickname = "OFFLINE";
        [Tooltip("Local UnityTransport port of the offline host (127.0.0.1).")]
        [SerializeField] private ushort _offlinePort = 7777;

        [Header("Game SFX bank")]
        [Tooltip("Gate test: a pure client (not the host) reports its game SFX bank ready only this many seconds after it " +
                 "connects, so the host's wait before loading Game can be seen in the Editor (MPPM). 0 = off.")]
        [SerializeField, Min(0f)] private float _clientSfxBankDelay;

        /// <summary>A local solo host can run on this platform (not WebGL), in any build: Quick Dispatch's last resort.</summary>
        public static bool SoloHostSupported => OFFLINE_NETCODE_SUPPORTED;

        /// <summary>An offline host can be started at all (dev build, not WebGL), regardless of the flag.</summary>
        public static bool OfflineHostSupported => DevFlagsAllowed && OFFLINE_NETCODE_SUPPORTED;

        /// <summary>The app booted with the offline authenticator (set by Bootstrapper): no lobbies this session.</summary>
        [AutoStaticsCleanup]
        public static bool BootedOffline { get; set; }

        /// <summary>The asset Bootstrapper booted with (for cheat status); null before boot.</summary>
        [AutoStaticsCleanup]
        public static DevLaunchSettingsSO Active;

        /// <summary>Effective flags (after release gating) plus live overrides, one per line, for the status cheat.</summary>
        public string Describe()
        {
            var b = new System.Text.StringBuilder();
            void Flag(string name, bool on) => b.Append("  [").Append(on ? 'x' : ' ').Append("] ").Append(name).Append('\n');
            b.Append("  dev flags allowed: ").Append(DevFlagsAllowed).Append('\n');
            Flag("OfflineNetcode", OfflineNetcode);
            Flag("ImmediateStartGameplayScene", ImmediateStartGameplayScene);
            Flag("InfiniteRestart", InfiniteRestart);
            Flag("RestartInPlaceOnGameEnd", RestartInPlaceOnGameEnd);
            Flag("DefeatDisabled (asset)", DefeatDisabled);
            Flag("DefeatDisabled (live)", DefeatDisabledActive);
            Flag("InfiniteTrainFuel", InfiniteTrainFuel);
            Flag("InfiniteMoney", InfiniteMoney);
            Flag("AutoStartTrain", AutoStartTrain);
            Flag("StationAutoDepart", StationAutoDepart);
            Flag("AutoRespawn", AutoRespawn);
            Flag("HideHud", HideHud);
            Flag("ShowOwnBodyInSceneView", ShowOwnBodyInSceneView);
            Flag("NoIntroManual", NoIntroManual);
            Flag("SkipIntro", SkipIntro);
            Flag("NoAnalyticsNotice", NoAnalyticsNotice);
            Flag("NoMicNotice", NoMicNotice);
            Flag("AnalyticsInEditor", AnalyticsInEditor);
            Flag("BootedOffline", BootedOffline);
            b.Append("  TimeScale: ").Append(TimeScale).Append("  SkipIntroScale: ").Append(SkipIntroScale).Append('\n');
            b.Append("  OfflineNickname: ").Append(OfflineNickname).Append("  OfflinePort: ").Append(OfflinePort).Append('\n');
            b.Append("  ClientSfxBankDelay: ").Append(ClientSfxBankDelay);
            return b.ToString();
        }

        public bool OfflineNetcode => DevFlagsAllowed && OFFLINE_NETCODE_SUPPORTED && _offlineNetcode;
        public bool ImmediateStartGameplayScene => DevFlagsAllowed && _immediateStartGameplayScene;
        // Infinite restart requires immediate start: without it nothing would launch the next game.
        public bool InfiniteRestart => ImmediateStartGameplayScene && _infiniteRestart;
        public bool RestartInPlaceOnGameEnd => DevFlagsAllowed && _restartInPlaceOnGameEnd;
        public bool DefeatDisabled => DevFlagsAllowed && _defeatDisabled;
        /// <summary>Live value (Bootstrapper copies the flag, the cheat flips it): Gameplay/GameFlow do not hold the asset.</summary>
        [AutoStaticsCleanup]
        public static bool DefeatDisabledActive;
        public bool InfiniteTrainFuel => DevFlagsAllowed && _infiniteTrainFuel;
        public bool InfiniteMoney => DevFlagsAllowed && _infiniteMoney;
        public bool AutoStartTrain => DevFlagsAllowed && _autoStartTrain;
        public bool StationAutoDepart => DevFlagsAllowed && _stationAutoDepart;
        public bool AutoRespawn => DevFlagsAllowed && _autoRespawn;
        public float TimeScale => DevFlagsAllowed ? Mathf.Clamp(_timeScale, MIN_TIME_SCALE, MAX_TIME_SCALE) : 1f;
        /// <summary>Copied here by Bootstrapper at startup: the Gameplay assembly does not reference Boot or hold the asset.</summary>
        [AutoStaticsCleanup]
        public static bool ShowOwnBodyInSceneViewActive;
        /// <summary>Copied here by Bootstrapper: the UI assembly does not hold the asset.</summary>
        [AutoStaticsCleanup]
        public static bool NoMicNoticeActive;
        public bool ShowOwnBodyInSceneView => DevFlagsAllowed && _showOwnBodyInSceneView;
        /// <summary>Read live every frame by HudCanvas through <see cref="Active"/>.</summary>
        public bool HideHud => DevFlagsAllowed && _hideHud;
        public bool NoIntroManual => DevFlagsAllowed && _noIntroManual;
        public bool SkipIntro => DevFlagsAllowed && _skipIntro;
        public bool NoAnalyticsNotice => DevFlagsAllowed && _noAnalyticsNotice;
        public bool NoMicNotice => DevFlagsAllowed && _noMicNotice;
        public bool AnalyticsInEditor => DevFlagsAllowed && _analyticsInEditor;
        public float SkipIntroScale => _skipIntroScale;
        public string OfflineNickname => string.IsNullOrWhiteSpace(_offlineNickname) ? "OFFLINE" : _offlineNickname;
        public ushort OfflinePort => _offlinePort;
        public float ClientSfxBankDelay => DevFlagsAllowed ? _clientSfxBankDelay : 0f;
    }
}
