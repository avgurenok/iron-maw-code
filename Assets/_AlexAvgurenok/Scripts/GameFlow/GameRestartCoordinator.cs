using Avgurenok.API;
using Avgurenok.Gameplay;
using Avgurenok.UI;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Avgurenok.GameFlow
{
    /// <summary>
    /// Restarts the game without unloading Game (IGameRestartService). The host orchestrates; each machine
    /// runs its local part on GameRestartRelay commands:
    ///   [host] Begin         -> all: blackout, block input, close pause
    ///   [host] despawn players, items, monster, run systems, train (last)
    ///   [host] Rebuild(seed) -> all: remove scene train/run-systems husks, rebuild world/path, reset IGameSessionResettable, Ack
    ///   [host] wait for Acks, spawn train, then RunSystems, from prefabs, and players
    ///   [host] Play          -> all: intro sequence -> LoadingScreen -> GameState.Playing
    /// Anything that lives with the train or players is recreated from prefabs; only persistent scene state
    /// (world/path, IGameSessionResettable singletons) is reset. The in-scene train and RunSystems are not destroyed on clients
    /// by NGO, so the host uses Despawn(false) and every machine removes the husk manually.
    /// </summary>
    internal sealed class GameRestartCoordinator : IGameRestartService, IInitializable, IDisposable
    {
        private const float BlackoutSeconds = 0.5f;
        private const float AckTimeoutSeconds = 15f;
        private const float GameEndRestartDelaySeconds = 1.5f;

        private readonly IRuntimeRegistry _registry;
        private readonly DevLaunchSettingsSO _devLaunch;

        private readonly Lazy<IWorldSeedService> _worldSeed = new(() => ServiceLocator.Resolve<IWorldSeedService>());
        private readonly Lazy<IInputWriteService> _input = new(() => ServiceLocator.Resolve<IInputWriteService>());
        private readonly Lazy<IGameStateWriteService> _gameState = new(() => ServiceLocator.Resolve<IGameStateWriteService>());

        private readonly HashSet<ulong> _acked = new();
        private readonly HashSet<ulong> _deadClients = new();
        private readonly CancellationTokenSource _cts = new();

        private IDisposable _relaySubscription;
        private IDisposable _healthSubscription;
        private GameRestartRelay _relay;
        private int _epoch;
        private bool _menuAutoStart;
        private MenuRestartRequest? _menuRestart;
        private bool _serverRestartRunning;
        private bool _gameEndRestartScheduled;
        private NetworkObject _locomotivePrefab;
        private NetworkObject _runSystemsPrefab;

        public bool IsInitialized { get; private set; }
        public bool IsRestarting { get; private set; }
        public int RestartCount { get; private set; }
        public bool RestartsInPlaceOnGameEnd => _devLaunch != null && _devLaunch.RestartInPlaceOnGameEnd;

        public event Action OnLocalRebuilding;
        public event Action<MenuRestartRequest> OnMenuRestartRequested;

        public GameRestartCoordinator(IRuntimeRegistry registry, DevLaunchSettingsSO devLaunch)
        {
            Guard.SafeFieldAssigning(ref _registry, registry);
            _devLaunch = devLaunch;
        }

        public void Initialize()
        {
            if (IsInitialized) return;
            IsInitialized = true;

            _relaySubscription = _registry.Subscribe<GameRestartRelay>(AttachRelay, DetachRelay);
            // Death is a server fact (PlayerHealth), not a client message, so "team wiped" can't be spoofed.
            _healthSubscription = _registry.Subscribe<PlayerHealth>(
                onAdd: h => h.OnDied += HandlePlayerHealthDied,
                onRemove: h => h.OnDied -= HandlePlayerHealthDied);
        }

        public void Dispose()
        {
            _cts.Cancel();
            _cts.Dispose();
            _relaySubscription?.Dispose();
            _relaySubscription = null;
            _healthSubscription?.Dispose();
            _healthSubscription = null;
            if (_relay != null) DetachRelay(_relay);
        }

        private void AttachRelay(GameRestartRelay relay)
        {
            if (_relay != null) DetachRelay(_relay);
            _relay = relay;
            relay.BeginRequested += HandleBegin;
            relay.RebuildRequested += HandleRebuild;
            relay.PlayRequested += HandlePlay;
            relay.Acked += HandleAck;
        }

        private void DetachRelay(GameRestartRelay relay)
        {
            relay.BeginRequested -= HandleBegin;
            relay.RebuildRequested -= HandleRebuild;
            relay.PlayRequested -= HandlePlay;
            relay.Acked -= HandleAck;
            if (_relay == relay) _relay = null;
        }

        public void Restart(bool newSeed) => RestartAsync(newSeed).Forget();

        public bool HasPreviousSeed { get; private set; }
        public ulong PreviousSeed { get; private set; }

        public UniTask<bool> RestartAsync(bool newSeed) => RestartCoreAsync(newSeed, 0UL);

        public UniTask<bool> RestartWithSeedAsync(ulong seed) => RestartCoreAsync(false, seed, explicitSeed: true);

        private async UniTask<bool> RestartCoreAsync(bool newSeed, ulong explicitValue, bool explicitSeed = false)
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsListening || !nm.IsServer)
            {
                Debug.LogWarning($"[{nameof(GameRestartCoordinator)}] Restart refused: only the host can restart the game (no running server).");
                return false;
            }
            if (_relay == null || !_relay.IsSpawned)
            {
                Debug.LogWarning($"[{nameof(GameRestartCoordinator)}] Restart refused: GameRestartRelay is not spawned (is CheatManager in Persistent?).");
                return false;
            }
            if (!SceneManager.GetSceneByName(ScenesKeys.Game).isLoaded || PlayerSpawnManager.Instance == null)
            {
                Debug.LogWarning($"[{nameof(GameRestartCoordinator)}] Restart refused: the Game scene is not loaded.");
                return false;
            }
            if (_serverRestartRunning || IsRestarting)
            {
                Debug.LogWarning($"[{nameof(GameRestartCoordinator)}] Restart refused: a restart is already in progress.");
                return false;
            }

            _serverRestartRunning = true;
            int epoch = ++_epoch;
            CancellationToken ct = _cts.Token;

            try
            {
                ulong current = _worldSeed.Value.GetOrCreateSeed();
                ulong seed = explicitSeed ? explicitValue : newSeed ? SeedGenerator.GenerateRandomSeed() : current;
                PreviousSeed = current;
                HasPreviousSeed = true;
                Debug.Log($"[{nameof(GameRestartCoordinator)}] 🔁 Restart #{epoch} — {(newSeed ? "NEW" : "same")} seed {SeedGenerator.Format(seed)}");

                _acked.Clear();
                _deadClients.Clear();
                _gameEndRestartScheduled = false;

                _relay.Server_Begin(epoch);
                await UniTask.Delay(TimeSpan.FromSeconds(BlackoutSeconds), ignoreTimeScale: true, cancellationToken: ct);

                ServerDespawnGame();
                // Despawn messages flush at frame end; Rebuild follows them in the same ordered stream.
                await UniTask.DelayFrame(3, cancellationToken: ct);

                _relay.Server_Rebuild(epoch, seed);
                if (!await WaitForAcksAsync(ct))
                    Debug.LogWarning($"[{nameof(GameRestartCoordinator)}] Restart #{epoch}: not every machine answered within {AckTimeoutSeconds:0} s — continuing.");

                ServerSpawnGame();
                await UniTask.DelayFrame(2, cancellationToken: ct);

                _relay.Server_Play(epoch);
                RestartCount++;
                Debug.Log($"[{nameof(GameRestartCoordinator)}] ✅ Restart #{epoch} done.");
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                Debug.LogError($"[{nameof(GameRestartCoordinator)}] Restart #{epoch} FAILED — see exception above. The session is in an undefined state.");
                return false;
            }
            finally
            {
                _serverRestartRunning = false;
                // A restart aborted midway must not lock the next one, which rebuilds everything anyway.
                IsRestarting = false;
            }
        }

        public void RequestMenuAutoStart() => _menuAutoStart = true;

        public bool ConsumeMenuAutoStart()
        {
            bool requested = _menuAutoStart;
            _menuAutoStart = false;
            return requested;
        }

        public void RequestMenuRestart(MenuRestartRequest request)
        {
            _menuRestart = request;
            if (request.HasSeed) _worldSeed.Value.ForceNextSeed(request.Seed);
            OnMenuRestartRequested?.Invoke(request);
        }

        public bool TryConsumeMenuRestart(out MenuRestartRequest request)
        {
            request = _menuRestart.GetValueOrDefault();
            bool requested = _menuRestart.HasValue;
            _menuRestart = null;
            return requested;
        }

        private void HandlePlayerHealthDied(PlayerHealth health)
        {
            if (health.IsServer) HandlePlayerDied(health.OwnerClientId);
        }

        private void HandlePlayerDied(ulong clientId)
        {
            if (!RestartsInPlaceOnGameEnd || IsRestarting) return;

            _deadClients.Add(clientId);
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsServer) return;

            // Game ends only when the whole team is dead; until then the dead wait on a black screen.
            foreach (ulong id in nm.ConnectedClientsIds)
                if (!_deadClients.Contains(id)) return;

            ScheduleGameEndRestart(GameEndRestartDelaySeconds);
        }

        private void ScheduleGameEndRestart(float delaySeconds)
        {
            if (!RestartsInPlaceOnGameEnd || _gameEndRestartScheduled || IsRestarting) return;
            _gameEndRestartScheduled = true;
            Debug.Log($"[{nameof(GameRestartCoordinator)}] 🏁 Game over — restarting in place (new seed) in {delaySeconds:0.0} s.");
            GameEndRestartAsync(delaySeconds).Forget();
        }

        private async UniTaskVoid GameEndRestartAsync(float delaySeconds)
        {
            try
            {
                await UniTask.Delay(TimeSpan.FromSeconds(delaySeconds), ignoreTimeScale: true, cancellationToken: _cts.Token);
                await RestartAsync(newSeed: true);
            }
            catch (OperationCanceledException) { }
            finally { _gameEndRestartScheduled = false; }
        }

        private void ServerDespawnGame() => GameSessionCleanup.ServerDespawnGame(_relay != null ? _relay.NetworkObject : null);

        private void ServerSpawnGame()
        {
            NetworkManager nm = NetworkManager.Singleton;
            ProceduralWorldDirector world = Object.FindAnyObjectByType<ProceduralWorldDirector>();
            RailroadGenerator railroad = world != null ? world.Railroad : null;

            NetworkObject prefab = ResolvePrefab<TrainAuthority>(nm, ref _locomotivePrefab);
            NetworkObject runPrefab = ResolvePrefab<RunSystems>(nm, ref _runSystemsPrefab);
            if (prefab == null || runPrefab == null || railroad == null)
                throw new InvalidOperationException("Cannot respawn the train: " +
                    (prefab == null ? "no registered network prefab has TrainAuthority." :
                     runPrefab == null ? "no registered network prefab has RunSystems." : "ProceduralWorldDirector/RailroadGenerator missing."));

            // Train first: clients then get it before the run systems that drive it.
            NetworkObject train = Object.Instantiate(prefab, railroad.TrainStartPosition, railroad.TrainStartRotation);
            train.Spawn(destroyWithScene: true);
            Object.Instantiate(runPrefab).Spawn(destroyWithScene: true);

            PlayerSpawnManager.Instance.SpawnAllPlayers(nm.ConnectedClientsIds.ToList());
        }

        // The registered network prefab whose root carries T (Locomotive: TrainAuthority, RunSystems: RunSystems).
        private static NetworkObject ResolvePrefab<T>(NetworkManager nm, ref NetworkObject cached) where T : Component
        {
            if (cached != null) return cached;
            foreach (NetworkPrefabsList list in nm.NetworkConfig.Prefabs.NetworkPrefabsLists)
                foreach (NetworkPrefab entry in list.PrefabList)
                    if (entry.Prefab != null && entry.Prefab.TryGetComponent<T>(out _))
                        return cached = entry.Prefab.GetComponent<NetworkObject>();
            return null;
        }

        private async UniTask<bool> WaitForAcksAsync(CancellationToken ct)
        {
            NetworkManager nm = NetworkManager.Singleton;
            float deadline = Time.unscaledTime + AckTimeoutSeconds;

            while (Time.unscaledTime < deadline)
            {
                bool all = true;
                foreach (ulong id in nm.ConnectedClientsIds)
                    if (!_acked.Contains(id)) { all = false; break; }
                if (all) return true;

                await UniTask.Yield(PlayerLoopTiming.Update, ct);
            }
            return false;
        }

        private void HandleAck(ulong clientId, int epoch)
        {
            if (epoch == _epoch) _acked.Add(clientId);
        }

        private void HandleBegin(int epoch)
        {
            _epoch = epoch;
            IsRestarting = true;

            if (_registry.TryGetFirst(out LoadingScreenController loadingScreen))
                loadingScreen.FadeToBlack(BlackoutSeconds);
            if (_registry.TryGetFirst(out GameUIHost uiHost) && uiHost.PauseMenu != null)
                uiHost.PauseMenu.ResetForRestart();

            // Same as the first-run intro: no action map listens, cursor hidden.
            _input.Value.SetActionMapToBlocked();
            _gameState.Value.ManuallySetState(GameState.Loading);
        }

        private void HandleRebuild(int epoch, ulong seed) => RebuildLocalAsync(epoch, seed).Forget();

        private async UniTaskVoid RebuildLocalAsync(int epoch, ulong seed)
        {
            try
            {
                // Scene-train husk: left by Despawn(false) on the host, by the despawn message on clients.
                foreach (TrainAuthority train in Object.FindObjectsByType<TrainAuthority>(FindObjectsInactive.Include))
                    if (train != null && !train.IsSpawned) Object.Destroy(train.gameObject);
                foreach (RunSystems run in Object.FindObjectsByType<RunSystems>(FindObjectsInactive.Include))
                    if (run != null && run.TryGetComponent(out NetworkObject runObject) && !runObject.IsSpawned) Object.Destroy(run.gameObject);
                await UniTask.NextFrame(_cts.Token);

                _worldSeed.Value.SetSeed(seed);

                ProceduralWorldDirector world = Object.FindAnyObjectByType<ProceduralWorldDirector>();
                TrainPath path = Object.FindAnyObjectByType<TrainPath>();
                if (world == null || path == null)
                    throw new InvalidOperationException("ProceduralWorldDirector/TrainPath not found in the Game scene.");

                world.Rebuild(seed);
                path.Rebuild();

                foreach (MonoBehaviour behaviour in Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include))
                    if (behaviour is IGameSessionResettable resettable)
                        resettable.ResetForNewGame();

                OnLocalRebuilding?.Invoke();

                // One frame so Destroy of the old world root and train husk completes before the new spawn.
                await UniTask.NextFrame(_cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                Debug.LogError($"[{nameof(GameRestartCoordinator)}] Local rebuild for restart #{epoch} failed.");
            }

            if (_relay != null) _relay.SendAck(epoch);
        }

        private void HandlePlay(int epoch)
        {
            IsRestarting = false;
            _input.Value.SetActionMapToBlocked();

            // From here it matches the first run: intro, then GameStartFlowCoordinator enables Player map and Playing.
            if (_registry.TryGetFirst(out LoadingScreenController loadingScreen))
                loadingScreen.PlayIntroSequence();
            else
                Debug.LogWarning($"[{nameof(GameRestartCoordinator)}] LoadingScreenController not found — new game starts without the intro.");
        }
    }
}
