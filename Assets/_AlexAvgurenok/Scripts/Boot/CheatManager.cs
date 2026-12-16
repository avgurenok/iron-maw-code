using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using Avgurenok.Boot.Cheats;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

namespace Avgurenok.Boot
{
    /// <summary>
    /// Single entry point for all project cheats. Lives in Persistent next to GameRestartRelay and the NetworkObject
    /// that restart needs to reach clients. Holds no cheats itself; it coordinates one CheatModule per area (Boot/Cheats).
    /// Gameplay systems contain no cheats: modules call their regular server API (or a static flag).
    ///
    /// Usage:
    ///   - CheatManager inspector (Play Mode): one section per module.
    ///   - Text commands (CheatConsole), ';'-separated, "help" lists them:
    ///       Unity CLI / Pipeline:  Avgurenok.Boot.CheatManager.Cmd("train.rush; persecutor.off")
    ///       browser (dev build):   cheat("tp.train")      // window.cheat is installed by IronMawCheats.jslib
    ///   - Typed: Avgurenok.Boot.CheatManager.Instance.Warmth.LoseLocal(25f);
    ///     Async commands return UniTask&lt;bool&gt; (true when the command completed).
    ///
    /// New area = CheatModule subclass in Boot/Cheats (+ RegisterCommands) + a property here + a section in CheatManagerEditor.
    /// In release builds every command is refused unless CheatSettingsSO.AllowInReleaseBuilds is on.
    /// </summary>
    public partial class CheatManager : MonoBehaviour
    {
        /// <summary>Editor and Development Builds always; release builds only when CheatSettingsSO allows it.</summary>
        public static bool CheatsAllowed => DevBuild.IsEnabled || CheatSettingsSO.Instance.AllowInReleaseBuilds;

        [AutoStaticsCleanup]
        public static CheatManager Instance { get; private set; }

        // Serialized for the seed field in the inspector; other modules have nothing to store.
        [SerializeField] private RestartCheats _restart = new();

        public RestartCheats Restart => _restart;
        public PlayerCheats Players { get; } = new();
        public WarmthCheats Warmth { get; } = new();
        public HunterCheats Hunter { get; } = new();
        public CreatureCheats Dogs { get; } = new();
        public OwlCheats Owl { get; } = new();
        public TrainCheats Train { get; } = new();
        public PersecutorCheats Persecutor { get; } = new();
        public BlockageCheats Blockages { get; } = new();
        public WorldCheats World { get; } = new();
        public AnomalyCheats Anomalies { get; } = new();
        public ConditionCheats Conditions { get; } = new();
        public WeatherCheats Weather { get; } = new();
        public RenderCheats Render { get; } = new();
        public EconomyCheats Economy { get; } = new();
        public TeleportCheats Teleport { get; } = new();
        public ItemCheats Items { get; } = new();
        public TimeCheats Time { get; } = new();
        public InputCheats Input { get; } = new();
        public MouseCheats Mouse { get; } = new();
        public PaperCheats Paper { get; } = new();
        public ProfileCheats Profile { get; } = new();
        public MetaCheats Meta { get; } = new();
        public LocCheats Loc { get; } = new();
        public NetCheats Net { get; } = new();
        public FirstPersonBodyCheats FpBody { get; } = new();
        public UiCheats Ui { get; } = new();

        private CheatConsole _console;

        /// <summary>All modules in section order, for Status() and the inspector.</summary>
        public IEnumerable<CheatModule> Modules
        {
            get
            {
                yield return _restart;
                yield return Players;
                yield return Warmth;
                yield return Hunter;
                yield return Dogs;
                yield return Owl;
                yield return Train;
                yield return Persecutor;
                yield return Blockages;
                yield return World;
                yield return Anomalies;
                yield return Conditions;
                yield return Weather;
                yield return Render;
                yield return Economy;
                yield return Teleport;
                yield return Items;
                yield return Time;
                yield return Input;
                yield return Mouse;
                yield return Paper;
                yield return Profile;
                yield return Meta;
                yield return Loc;
                yield return Net;
                yield return FpBody;
                yield return Ui;
            }
        }

        public CheatConsole Console
        {
            get
            {
                if (_console != null) return _console;
                _console = new CheatConsole();
                _console.Add("status", "[module ...]", "state of every module; with names only those (e.g. status train economy items teleport)", a => "\n" + Status(a.Count > 0 ? a.Rest(0).Split(' ') : null));
                foreach (CheatModule module in Modules) module.RegisterCommands(_console);
                return _console;
            }
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] private static extern void IronMaw_InstallCheatConsole(string gameObjectName);
#endif

        private void Awake()
        {
            Instance = this;
#if UNITY_WEBGL && !UNITY_EDITOR
            if (CheatsAllowed) IronMaw_InstallCheatConsole(gameObject.name);
#endif
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        /// <summary>Runs a command line and logs the result. Instance method with one string arg so browser SendMessage can call it.</summary>
        public string Run(string commandLine)
        {
            string result = CheatsAllowed ? Console.Execute(commandLine) : "Cheats are disabled in release builds.";
            Debug.Log("[Cheats] " + result);
            return result;
        }

        /// <summary>Short CLI entry: CheatManager.Cmd("help").</summary>
        public static string Cmd(string commandLine) =>
            Instance != null ? Instance.Run(commandLine) : "CheatManager is not loaded (not in Play Mode?).";

        /// <summary>State of every module, one line per module.</summary>
        public string Status(string[] only = null)
        {
            var builder = new StringBuilder();
            if (only == null || only.Length == 0) AppendGameStatus(builder);
            foreach (CheatModule module in Modules)
            {
                if (only != null && only.Length > 0 && !System.Array.Exists(only, f => module.Title.StartsWith(f, System.StringComparison.OrdinalIgnoreCase) || module.Prefix.Equals(f, System.StringComparison.OrdinalIgnoreCase))) continue;
                string status = module.Status();
                if (string.IsNullOrEmpty(status)) continue;
                if (builder.Length > 0) builder.Append('\n');
                builder.Append(module.Title).Append(": ").Append(status);
            }
            return builder.ToString();
        }

        /// <summary>App, scene, player and DevLaunch info above the module lines; missing parts say so.</summary>
        private static void AppendGameStatus(StringBuilder b)
        {
            b.Append("App: ").Append(UnityEngine.Application.productName).Append(' ').Append(UnityEngine.Application.version)
                .Append(" | Unity ").Append(UnityEngine.Application.unityVersion)
                .Append(" | ").Append(UnityEngine.Application.platform)
                .Append(UnityEngine.Application.isEditor ? " (Editor)" : string.Empty)
                .Append(UnityEngine.Debug.isDebugBuild ? " dev" : " release").Append('\n');
            b.Append("Time: t=").Append(UnityEngine.Time.time.ToString("0.0")).Append("s frame=").Append(UnityEngine.Time.frameCount)
                .Append(" scale=").Append(UnityEngine.Time.timeScale)
                .Append(" fps~").Append(UnityEngine.Time.unscaledDeltaTime > 0f ? (1f / UnityEngine.Time.unscaledDeltaTime).ToString("0") : "?").Append('\n');
            b.Append("Screen: ").Append(UnityEngine.Screen.width).Append('x').Append(UnityEngine.Screen.height)
                .Append(" | GPU ").Append(UnityEngine.SystemInfo.graphicsDeviceName).Append(" (").Append(UnityEngine.SystemInfo.graphicsDeviceType).Append(")\n");
            b.Append("Memory: ").Append((System.GC.GetTotalMemory(false) / (1024 * 1024))).Append(" MB managed\n");

            b.Append("Scenes:");
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            {
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                b.Append(' ').Append(scene.name).Append(scene.isLoaded ? string.Empty : "(loading)");
            }
            var active = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            b.Append(" | active: ").Append(active.name);
            if (!UnityEngine.SceneManagement.SceneManager.GetSceneByName("Game").isLoaded)
                b.Append(" | Game scene not loaded: run data unavailable");
            b.Append('\n');

            if (ServiceLocator.TryResolve(out IPlayerRegistry players) && players != null)
                // AllPlayers logs a warning while the registry is not spawned; an inactive one has nobody anyway.
                b.Append("Players: ").Append(players.IsActive ? "active, " : "inactive, ")
                    .Append(players.IsActive ? players.AllPlayers?.Count ?? 0 : 0).Append(" registered\n");
            else
                b.Append("Players: registry not spawned\n");

            if (ServiceLocator.TryResolve(out ILoadingScreenService loading) && loading != null)
                b.Append("Intro: ").Append(loading.IsIntroPlaying ? "playing (screen still covered: wait before shots)" : "done").Append('\n');
            b.Append("Bootstrapped: ").Append(Bootstrapper.IsBootstrapped).Append('\n');
            DevLaunchSettingsSO dev = DevLaunchSettingsSO.Active;
            if (dev != null) b.Append("DevLaunch:\n").Append(dev.Describe()).Append('\n');
            else b.Append("DevLaunch: not available (Bootstrapper has not run)\n");
            b.Append("Modules:");
        }
    }
}
