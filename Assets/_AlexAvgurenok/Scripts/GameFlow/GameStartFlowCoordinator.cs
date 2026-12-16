using Avgurenok.API;
using Avgurenok.Gameplay;
using System;
using System.Collections.Generic;
using UnityEngine.SceneManagement;

namespace Avgurenok.GameFlow
{
    /// <summary>
    /// Coordinates the game-start sequence after NGO finishes loading the game scene.
    ///
    /// Flow (per machine):
    ///   [Host]   OnAllClientsLoaded  → SpawnAllPlayers
    ///   [All]    OnLocalTransitionCompleted → LoadingScreen.PlayIntroSequence()
    ///   [All]    LoadingScreen.OnSequenceCompleted → ManuallySetState(Playing) 🎮
    ///
    /// The loading screen intentionally holds longer than the load itself,
    /// so spawn is guaranteed to be done before the screen fades in.
    /// </summary>
    internal class GameStartFlowCoordinator : IDisposable, IInitializable, IGameStartFlowCoordinator
    {
        private readonly IClientKickingService _clientKickingService;
        private readonly IRuntimeRegistry _runtimeRegistry;
        private readonly INetworkSceneTransitioner _networkTransitioner;

        private readonly Lazy<IGameStateWriteService> _gameStateWriteService =
             new(() => ServiceLocator.Resolve<IGameStateWriteService>());
        private readonly Lazy<IInputWriteService> _inputWriteService =
             new(() => ServiceLocator.Resolve<IInputWriteService>());

        public bool IsInitialized { get; private set; } = false;

        private CompositeDisposable _disposables = new();
        private CompositeDisposable _spawnSubscriptions;

        private PlayerSpawnManager _spawnManager;
        private ILoadingScreenService _loadingScreen;

        // Strategy pattern: swapped between "waiting for SpawnManager" and "ready to start"
        private Action<string, LoadSceneMode, List<ulong>, List<ulong>> _onClientsLoaded;

        // Cache for the race condition: scene loaded before SpawnManager arrived
        private string _lastCachedSceneName;
        private LoadSceneMode _lastCachedLoadSceneMode;
        private List<ulong> _lastCachedLoadedPlayers;
        private List<ulong> _lastCachedKickedPlayers;

        internal GameStartFlowCoordinator(
            IClientKickingService clientKickingService,
            IRuntimeRegistry runtimeRegistry,
            INetworkSceneTransitioner networkTransitioner)
        {
            Guard.SafeFieldAssigning(ref _clientKickingService, clientKickingService);
            Guard.SafeFieldAssigning(ref _runtimeRegistry, runtimeRegistry);
            Guard.SafeFieldAssigning(ref _networkTransitioner, networkTransitioner);
        }

        public void Initialize()
        {
            if (IsInitialized) return;
            IsInitialized = true;

            SetWaitingForSpawnManager();

            _disposables.AddSubscriptions(
                (() => _networkTransitioner.OnAllClientsLoaded += HandleAllClientsLoaded,
                 () => _networkTransitioner.OnAllClientsLoaded -= HandleAllClientsLoaded),
                // 🎬 Local client finished loading → trigger the cinematic sequence
                (() => _networkTransitioner.OnLocalTransitionCompleted += HandleLocalTransitionCompleted,
                 () => _networkTransitioner.OnLocalTransitionCompleted -= HandleLocalTransitionCompleted));

            _disposables.Add(_runtimeRegistry.Subscribe<PlayerSpawnManager>(
                sm => Attach(sm),
                sm => Detach(sm)));

            // Subscribe to LoadingScreen as soon as it registers (it's on Bootstrap canvas)
            _disposables.Add(_runtimeRegistry.Subscribe<LoadingScreenController>(
                ls => AttachLoadingScreen(ls),
                ls => DetachLoadingScreen(ls)));
        }

        public void Dispose() => DisposableExtensions.SafeDispose(ref _spawnSubscriptions, ref _disposables);

        private void AttachLoadingScreen(ILoadingScreenService ls)
        {
            _loadingScreen = ls;
            _loadingScreen.OnSequenceCompleted += HandleSequenceCompleted;
        }

        private void DetachLoadingScreen(ILoadingScreenService ls)
        {
            if (_loadingScreen != null)
                _loadingScreen.OnSequenceCompleted -= HandleSequenceCompleted;
            _loadingScreen = null;
        }

        /// <summary>
        /// Called on every machine separately when their local scene load finishes.
        /// Starts the cinematic here, not in OnAllClientsLoaded (host-only).
        /// Input must be Blocked before the intro: GameState stays non-Playing through the fade,
        /// and an ESC reaching PauseMenuController.Open() in that window desyncs pause from GameState.
        /// </summary>
        private void HandleLocalTransitionCompleted(string sceneName)
        {
            _inputWriteService.Value.SetActionMapToBlocked();
            _loadingScreen?.PlayIntroSequence();
        }

        /// <summary>
        /// Host-only: all clients loaded → safe to spawn.
        /// Spawn happens under the black screen, so it's invisible to players. ✅
        /// </summary>
        private void HandleAllClientsLoaded(
            string sceneName, LoadSceneMode mode,
            List<ulong> loadedPlayers, List<ulong> kickedPlayers)
        {
            _onClientsLoaded(sceneName, mode, loadedPlayers, kickedPlayers);
        }

        /// <summary>
        /// Fired by LoadingScreen on every client after the full fade-in completes.
        /// Player map is set explicitly before Playing so closing the Blocked window
        /// doesn't depend on GameState subscriber order.
        /// </summary>
        private void HandleSequenceCompleted()
        {
            _inputWriteService.Value.SetActionMapToPlayer();
            _gameStateWriteService.Value.ManuallySetState(GameState.Playing);
        }

        private void Attach(PlayerSpawnManager spawnManager)
        {
            if (_spawnSubscriptions != null) Detach(spawnManager);
            _spawnSubscriptions = new();
            _spawnManager = spawnManager;

            _onClientsLoaded = (sceneName, mode, loaded, kicked) =>
                SpawnPlayers(loaded);

            // Race condition: clients loaded before SpawnManager arrived
            if (_lastCachedLoadedPlayers != null)
                SpawnPlayers(_lastCachedLoadedPlayers);
        }

        private void Detach(PlayerSpawnManager _)
        {
            DisposableExtensions.SafeDispose(ref _spawnSubscriptions);
            _spawnManager = null;
            SetWaitingForSpawnManager();
        }

        private void SpawnPlayers(List<ulong> loadedPlayers)
        {
            _spawnManager.SpawnAllPlayers(loadedPlayers);
            // 🔔 Note: GameState.Playing is set via HandleSequenceCompleted (loading screen end),
            // NOT here — ensures state flips only after the cinematic completes on each client.
        }

        private void SetWaitingForSpawnManager()
        {
            _onClientsLoaded = (sceneName, mode, loaded, kicked) =>
            {
                _lastCachedSceneName = sceneName;
                _lastCachedLoadSceneMode = mode;
                _lastCachedLoadedPlayers = loaded;
                _lastCachedKickedPlayers = kicked;
            };
        }

        /// <summary>
        /// Clears all transient cache back to the post-Initialize state; call when returning to MainMenu.
        /// A stale _lastCachedLoadedPlayers would make the next session's Attach spawn players from an
        /// outdated clientId list before its own HandleAllClientsLoaded.
        /// </summary>
        public void ResetForNewSession()
        {
            _lastCachedSceneName = null;
            _lastCachedLoadSceneMode = default;
            _lastCachedLoadedPlayers = null;
            _lastCachedKickedPlayers = null;

            if (_spawnManager != null)
                Detach(_spawnManager);
            else
                SetWaitingForSpawnManager();
        }
    }
}