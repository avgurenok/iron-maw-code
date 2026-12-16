using Avgurenok.API;
using Unity.Scripting.LifecycleManagement;
using Avgurenok.Core;
using Avgurenok.GameFlow;
using Avgurenok.Gameplay;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Avgurenok.Boot
{
    // Lives in the Persistent scene, which is never unloaded, so no DontDestroyOnLoad.
    [DefaultExecutionOrder(-10000)]
    public partial class Bootstrapper : MonoBehaviour
    {
        [AutoStaticsCleanup]
        public static bool IsBootstrapped { get; private set; } = false;

        [SerializeField, RequiredValue] private List<InterfaceReference<IService>> _monoBehaviourServices;
        [SerializeField, RequiredValue] private LobbySystemGlobalSettingsSO _lobbySystemGlobalSettings;
        [Tooltip("Single dev launch control panel: Immediate Start, Skip Intro, Offline Netcode.")]
        [SerializeField, RequiredValue] private DevLaunchSettingsSO _devLaunchSettings;
        [Tooltip("Main-menu meta shops sold for Sovereigns (outfits; wired by IRON MAW/Player/Setup Outfits). Item Ids are global.")]
        [SerializeField] private List<MetaShopCatalogSO> _metaShops = new();

        private readonly LobbyFlowFactory _lobbyFlowFactory = new();
        private readonly LobbyQueryService _lobbyQueryService = new();
        private readonly LobbyAdminService _lobbyAdminService = new();
        private readonly NetworkManagerStarter _relayNetcodeStarter = new();
        private readonly LobbyEventInterpreter _lobbyEventInterpreter = new();
        private readonly LobbyStateService _lobbyStateService = new();
        private readonly NetworkSceneTransitioner _networkSceneTransitioner = new();
        private readonly SceneFlowService _sceneFlowService = new();
        private readonly GraphicsCapabilityService _graphicsCapabilityService = new();
        private readonly VoiceChatAvailabilityService _voiceChatAvailabilityService = new();
        private readonly RelayAdminService _relayAdminService = new();
        private readonly ConnectionWatchdogService _connectionWatchdogService = new();
        private readonly RuntimeRegistry _runtimeRegistry = new();

        private PauseMenuFlowCoordinator _pauseMenuFlowCoordinator;
        private IAuthenticator _authenticator;
        private LobbyGenerator _lobbyGenerator;
        private LobbyListRefresher _lobbyListRefresher;
        private LobbyFlowCoordinator _lobbyFlowCoordinator;

        /// <summary>Dev cheats (NetCheats) drive the menu flow through it.</summary>
        internal LobbyFlowCoordinator LobbyFlow => _lobbyFlowCoordinator;
        private ClientKickingService _clientKickingService;
        private GameRestartCoordinator _gameRestartCoordinator;
        private GameStartFlowCoordinator _gameStartFlowCoordinator;
        private MainMenuFlowCoordinator _mainMenuFlowCoordinator;
        private CoreGameplayStartFlowCoordinator _coreGameplayStartFlowCoordinator;
        private RunEndCoordinator _runEndCoordinator;
        private readonly SessionExitGate _sessionExitGate = new();

        private CompositeDisposable _globalCompositeDisposable = new();
        private bool _isDestroyed = false;

        private void Awake()
        {
            if (IsBootstrapped)
            {
                throw new InvalidOperationException($"[{nameof(Bootstrapper)}] |WARNING| |WARNING| Method AWAKE called more than once. Please check scene hierarchy. |WARNING| |WARNING|");
            }
            IsBootstrapped = true;

            // Must run first, before service registration and any scene load: the mip limit only applies
            // to textures loaded afterwards. The later Initialize() via InitializeAllIfInitializable is idempotent.
            _graphicsCapabilityService.Initialize();

            // Not EnsurePersistentSceneLoadedAsync(): this Awake already proves Persistent is loaded,
            // and loading it again additively would duplicate the scene. This only sets a flag.
            _sceneFlowService.MarkPersistentAsLoaded();

            // Offline Netcode skips UGS entirely; Unity Authentication has no offline mode, so the service itself is swapped.
            _authenticator = _devLaunchSettings.OfflineNetcode ? new OfflineAuthenticator() : new AnonAuthenticator();
            DevLaunchSettingsSO.BootedOffline = _devLaunchSettings.OfflineNetcode;
            if (_devLaunchSettings.OfflineNetcode)
                Debug.Log($"[{nameof(Bootstrapper)}] 🔌 OFFLINE NETCODE: Unity Authentication / Relay / Lobby are bypassed (DevLaunchSettings).");

            DevLaunchSettingsSO.Active = _devLaunchSettings;
            DevLaunchSettingsSO.ShowOwnBodyInSceneViewActive =_devLaunchSettings.ShowOwnBodyInSceneView;
            DevLaunchSettingsSO.NoMicNoticeActive = _devLaunchSettings.NoMicNotice;
            DevLaunchSettingsSO.DefeatDisabledActive = _devLaunchSettings.DefeatDisabled;

            _lobbyGenerator = new(_relayNetcodeStarter, _authenticator);
            _lobbyListRefresher = new(_lobbySystemGlobalSettings);
            _clientKickingService = new ClientKickingService(_relayAdminService, _lobbyAdminService);
            _gameRestartCoordinator = new GameRestartCoordinator(_runtimeRegistry, _devLaunchSettings);

            var plainServices = new IService[]
            {
                _authenticator,
                _lobbyQueryService,
                _lobbyAdminService,
                _relayNetcodeStarter,
                _lobbyGenerator,
                _runtimeRegistry,
                _lobbyStateService,
                _lobbyListRefresher,
                _lobbyEventInterpreter,
                _relayAdminService,
                _clientKickingService,
                _networkSceneTransitioner,
                _connectionWatchdogService,
                _sceneFlowService,
                _graphicsCapabilityService,
                _voiceChatAvailabilityService,
                _gameRestartCoordinator,
                new WorldSeedService(),
                new ConnectionQualityService(),
                new UserDataResetService(),
                new AccountService(_authenticator, _devLaunchSettings.OfflineNetcode),
                new PlayerStatsService(_metaShops),
                new ShiftReportService(),
                new AnalyticsService(_devLaunchSettings.NoAnalyticsNotice, _devLaunchSettings.AnalyticsInEditor)
            };

            RegisterAllServices(plainServices);

            RegisterAllServices(_monoBehaviourServices);

            if (!_lobbyFlowFactory.TryCreate(_devLaunchSettings, _lobbySystemGlobalSettings, out _lobbyFlowCoordinator))
                Debug.LogError("Failed to create LobbyFlowCoordinator: missing required services.");
            else _lobbyFlowCoordinator.Initialize();

            _gameStartFlowCoordinator = new(_clientKickingService, _runtimeRegistry, _networkSceneTransitioner);
            _gameStartFlowCoordinator.Initialize();

            _pauseMenuFlowCoordinator = new(
                ServiceLocator.Resolve<ILobbyWriteService>(),
                ServiceLocator.Resolve<ILobbyReadService>(),
                ServiceLocator.Resolve<IGameStateWriteService>(),
                _connectionWatchdogService,
                _runtimeRegistry,
                _gameStartFlowCoordinator,
                _sessionExitGate);
            _pauseMenuFlowCoordinator.Initialize();

            _runEndCoordinator = new(_runtimeRegistry, _networkSceneTransitioner, _gameStartFlowCoordinator, _sessionExitGate);
            _runEndCoordinator.Initialize();

            _coreGameplayStartFlowCoordinator = new(
                ServiceLocator.Resolve<ILobbyReadService>(),
                _runtimeRegistry,
                _devLaunchSettings);
            _coreGameplayStartFlowCoordinator.Initialize();

            _mainMenuFlowCoordinator = new();

            _globalCompositeDisposable.Add(plainServices);

            _globalCompositeDisposable.Add(_lobbyFlowCoordinator, _gameStartFlowCoordinator, _mainMenuFlowCoordinator, _pauseMenuFlowCoordinator, _coreGameplayStartFlowCoordinator, _runEndCoordinator);

            plainServices.InitializeAllIfInitializable();
            _monoBehaviourServices.Select(s => s.Value).InitializeAllIfInitializable();
            // The real entry point (Persistent -> MainMenu) runs from Start(), after stray scenes are unloaded.
        }

        /// <summary>
        /// The game starts from Persistent alone; any other loaded scene is unloaded, since SceneFlowService
        /// would never know about it. Start, not Awake: scenes from the same load are not yet isLoaded in Awake,
        /// and SetActiveScene/GetRootGameObjects throw there.
        /// </summary>
        private void Start() => StartApplicationAsync().Forget();

        private async UniTaskVoid StartApplicationAsync()
        {
            Scene persistent = gameObject.scene;
            SceneManager.SetActiveScene(persistent);

            for (int i = SceneManager.sceneCount - 1; i >= 0; i--)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (scene == persistent || !scene.isLoaded) continue;

                Debug.LogWarning($"[{nameof(Bootstrapper)}] Scene '{scene.name}' was loaded next to Persistent at boot — unloading it.");
                foreach (GameObject root in scene.GetRootGameObjects())
                    root.SetActive(false);
                await SceneManager.UnloadSceneAsync(scene);
            }

            if (_isDestroyed) return;
            // Only now: otherwise MainMenu could load beside a copy being unloaded and GetSceneByName could return it.
            _mainMenuFlowCoordinator.Initialize();
        }

        /// <summary>
        /// NGO 3.0 pulls in Netcode-for-Entities, whose GameObjectPhysicsSimulateSystem.OnCreate() lazily sets
        /// <c>Physics.simulationMode = Script</c>, while its own Simulate() never runs here (no GhostRigidbodyData),
        /// so every dynamic Rigidbody freezes (thrown items hung in mid-air). Re-asserted every frame because
        /// the hijack happens lazily whenever NGO creates its Entities World.
        /// </summary>
        private void Update()
        {
            if (Physics.simulationMode != SimulationMode.FixedUpdate)
                Physics.simulationMode = SimulationMode.FixedUpdate;

            // Dev time scale every frame so the asset slider works live in Play Mode.
            GameClock.ApplyScale(GameClock.CheatScaleOverride > 0f ? GameClock.CheatScaleOverride : _devLaunchSettings.TimeScale);
        }

        private void OnApplicationQuit() => OnDestroy();

        private void OnDestroy()
        {
            if (_isDestroyed) return;
            _isDestroyed = true;
            DisposableExtensions.SafeDispose(ref _globalCompositeDisposable);

            // With Domain Reload disabled these statics survive Stop/Play; without the reset the second Play
            // throws on the IsBootstrapped guard. Reset on exit, since OnDestroy fires reliably on Play Mode stop.
            IsBootstrapped = false;
            ServiceLocator.Clear();
            // GameClock statics and Time.timeScale also survive Stop/Play without Domain Reload.
            GameClock.ApplyScale(1f);
        }

        private void RegisterAllServices(IEnumerable<IService> services)
        {
            foreach (IService service in services)
            {
                IEnumerable<(Type ServiceInterfaceType, object Implementation)> enumerable =
                    service.GetAllServices();

                List<(Type ServiceInterfaceType, object Implementation)> allObjectServices =
                    enumerable.ToList();
                if (allObjectServices == null || allObjectServices.Count == 0 || allObjectServices[0].Implementation == null)
                {
                    RegisterNewOnly(service);
                    continue;
                }
                RegisterWithReflection(enumerable);
            }
        }

        private void RegisterAllServices(IEnumerable<InterfaceReference<IService>> services)
        {
            foreach (InterfaceReference<IService> service in services)
            {
                IEnumerable<(Type ServiceInterfaceType, object Implementation)> enumerable =
                    service.Value.GetAllServices();

                List<(Type ServiceInterfaceType, object Implementation)> allObjectServices =
                    enumerable.ToList();
                if (allObjectServices == null || allObjectServices.Count == 0 || allObjectServices[0].Implementation == null)
                {
                    RegisterNewOnly(service.Value);
                    continue;
                }
                RegisterWithReflection(enumerable);
            }
        }

        private void RegisterWithReflection(IEnumerable<(Type ServiceInterfaceType, object Implementation)> services)
        {
            var method = GetType().GetMethod(
                nameof(RegisterNewOnly),
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
            );

            foreach (var item in services)
            {
                var iface = item.ServiceInterfaceType;
                var impl = item.Implementation;

                var generic = method.MakeGenericMethod(iface);
                generic.Invoke(this, new[] { impl });
            }
        }

        private void RegisterNewOnly<T>(T service) where T : IService
        {
            ServiceLocator.RegisterNewOnly(service);
        }
    }
}
