using Avgurenok.API;
using Avgurenok.Gameplay;
using Avgurenok.UI;
using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using UnityEngine;

namespace Avgurenok.GameFlow
{
    // Wires the in-game pause menu to lobby leave/shutdown and to forced disconnects (host lost, kicked).
    internal class PauseMenuFlowCoordinator : IDisposable, IInitializable
    {
        private readonly ILobbyWriteService _lobbyWrite;
        private readonly ILobbyReadService _lobbyRead;
        private readonly IGameStateWriteService _gameStateWrite;
        private readonly IConnectionWatchdogService _connectionWatchdog;
        private readonly IRuntimeRegistry _runtimeRegistry;
        private readonly IGameStartFlowCoordinator _gameStartFlow;
        private readonly SessionExitGate _exitGate;
        private readonly Lazy<IGameRestartService> _restart =
            new(() => ServiceLocator.Resolve<IGameRestartService>());
        private readonly Lazy<IInputWriteService> _inputWrite =
            new(() => ServiceLocator.Resolve<IInputWriteService>());
        private readonly Lazy<ISceneFlowService> _sceneFlow =
            new(() => ServiceLocator.Resolve<ISceneFlowService>());
        private readonly Lazy<INetworkSceneTransitioner> _networkSceneTransitioner =
            new(() => ServiceLocator.Resolve<INetworkSceneTransitioner>());

        // LoadingScreenController is a scene-local MonoBehaviour in IRuntimeRegistry, not a ServiceLocator
        // service, so it is resolved via _runtimeRegistry.TryGetFirst at use time rather than cached.

        private PauseMenuController _pauseMenu;
        private CompositeDisposable _disposables = new();
        private CompositeDisposable _subscriptionDisposables;

        // Guards against concurrent leaves: a voluntary leave and a forced end (or a lobby close plus a
        // kick event) can fire almost together, and LeaveLobbyAndShutdownNetworkManagerAsync is not
        // guaranteed to be idempotent.
        private bool _isLeavingSession;

        // Cancelled in Dispose so a pending forced-end delay can't touch disposed menus/services.
        private CancellationTokenSource _cts = new();

        // True only if PlayForcedDisconnectSequence actually ran for this leave, so the blackout is
        // cleared only when it was raised (and only when the controller was found).
        private bool _forcedDisconnectBlackoutActive;

        public bool IsInitialized { get; private set; }

        public PauseMenuFlowCoordinator(
            ILobbyWriteService lobbyWrite,
            ILobbyReadService lobbyRead,
            IGameStateWriteService gameStateWrite,
            IConnectionWatchdogService connectionWatchdog,
            IRuntimeRegistry runtimeRegistry,
            IGameStartFlowCoordinator gameStartFlow,
            SessionExitGate exitGate)
        {
            Guard.SafeFieldAssigning(ref _exitGate, exitGate);
            Guard.SafeFieldAssigning(ref _lobbyWrite, lobbyWrite);
            Guard.SafeFieldAssigning(ref _lobbyRead, lobbyRead);
            Guard.SafeFieldAssigning(ref _gameStateWrite, gameStateWrite);
            Guard.SafeFieldAssigning(ref _connectionWatchdog, connectionWatchdog);
            Guard.SafeFieldAssigning(ref _runtimeRegistry, runtimeRegistry);
            Guard.SafeFieldAssigning(ref _gameStartFlow, gameStartFlow);
        }

        public void Initialize()
        {
            if (IsInitialized) return;
            IsInitialized = true;
            _disposables.Add(_runtimeRegistry.Subscribe<GameUIHost>(Attach, Detach));
        }

        private void Attach(GameUIHost host)
        {
            if (_subscriptionDisposables != null) Detach(host);
            _subscriptionDisposables = new CompositeDisposable();
            _pauseMenu = host.PauseMenu;

            // New Game session: reset explicitly instead of relying only on the finally block of a
            // previous leave whose async tail may still be running.
            _isLeavingSession = false;
            _forcedDisconnectBlackoutActive = false;

            _subscriptionDisposables.AddSubscriptions(
                (() => _pauseMenu.OnLeaveRequested += HandleLeaveRequested,
                () => _pauseMenu.OnLeaveRequested -= HandleLeaveRequested),

                (() => _connectionWatchdog.OnForcedSessionEnd += HandleForcedSessionEnd,
                () => _connectionWatchdog.OnForcedSessionEnd -= HandleForcedSessionEnd),

                (() => _restart.Value.OnMenuRestartRequested += HandleMenuRestartRequested,
                () => _restart.Value.OnMenuRestartRequested -= HandleMenuRestartRequested));

            // The host can vanish while the client is still loading Game, before we subscribed above.
            // The watchdog lives from Boot, so consume any session end that happened in that window.
            if (_connectionWatchdog.TryConsumePendingSessionEnd(out var pendingReason))
                HandleForcedSessionEnd(pendingReason);
        }
        private void Detach(GameUIHost _) => DisposableExtensions.SafeDispose(ref _subscriptionDisposables);

        private void HandleLeaveRequested()
        {
            if (_isLeavingSession) return;
            LeaveAndReturnToMainMenuAsync(TimeSpan.Zero).Forget();
        }

        // Cheat restart through MainMenu: leave exactly like the pause menu; LobbyFlowCoordinator starts the new game.
        private void HandleMenuRestartRequested(MenuRestartRequest _) => HandleLeaveRequested();

        // Death does not leave to the menu: dead players stay in the session as corpses. Whoever decides
        // the session's fate subscribes to PlayerHealth via IRuntimeRegistry (currently GameRestartCoordinator).
        // The route is endless, so reaching its end is not a game end either (TrainAuthority logs it as an error).

        private void HandleForcedSessionEnd(SessionEndReason reason)
        {
            // Always consume the pending reason, even while we are leaving ourselves: our own Shutdown()
            // raises a disconnect too, and a stale HostLost would otherwise fire on the NEXT healthy
            // session's Attach (confirmed in a production log).
            _connectionWatchdog.TryConsumePendingSessionEnd(out _);

            // A lost-run return already owns the exit and handles a dropped host itself.
            if (_isLeavingSession || _exitGate.IsBusy) return;

            // The pause sheet shows the reason for 2.5 s at most; MainMenu repeats it on paper so it can't be missed.
            _connectionWatchdog.RememberMenuNotice(reason);

            // Start the blackout before Shutdown() despawns the player camera, which otherwise shows a
            // hard black frame with no UI. The fade (~0.5 s) fits inside the 2.5 s delay below.
            // Without a LoadingScreenController we still show the UI and leave.
            if (_runtimeRegistry.TryGetFirst<LoadingScreenController>(out var loadingScreen))
            {
                loadingScreen.PlayForcedDisconnectSequence();
                _forcedDisconnectBlackoutActive = true;
            }
            else
            {
                Debug.LogWarning($"[{nameof(PauseMenuFlowCoordinator)}] LoadingScreenController not found — skipping forced-disconnect blackout.");
            }

            // The event can arrive between Detach and the next Attach. Use Unity's != null, not ?.,
            // so a destroyed (fake-null) PauseMenuController is detected.
            if (_pauseMenu != null)
                _pauseMenu.ShowForcedSessionEnd(reason);

            LeaveAndReturnToMainMenuAsync(TimeSpan.FromSeconds(2.5)).Forget();
        }

        private async UniTaskVoid LeaveAndReturnToMainMenuAsync(TimeSpan delay)
        {
            // Set before the await so a second call can't slip through during the delay.
            if (_isLeavingSession || !_exitGate.TryEnter()) return;
            _isLeavingSession = true;

            var ct = _cts.Token;
            LoadingScreenController loadingScreen = null;
            bool returnScreenShown = false;

            try
            {
                if (delay > TimeSpan.Zero)
                    await UniTask.Delay(delay, cancellationToken: ct);

                // No pause/Esc into a closing session while the return screen fades in.
                _inputWrite.Value.SetActionMapToBlocked();

                if (_runtimeRegistry.TryGetFirst(out loadingScreen))
                {
                    try
                    {
                        await loadingScreen.BeginReturnToMenuAsync(ct);
                        returnScreenShown = true;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Debug.LogException(ex);
                        Debug.LogError($"[{nameof(PauseMenuFlowCoordinator)}] Return screen failed to show — leaving without it.");
                    }
                }
                else
                {
                    Debug.LogWarning($"[{nameof(PauseMenuFlowCoordinator)}] LoadingScreenController not found — returning to MainMenu without a loading screen.");
                }

                // The return screen covers everything now; the forced-end message and its blackout can go.
                if (returnScreenShown) ClearForcedDisconnectBlackout();

                // May throw, especially on forced end (lobby already closed). Swallow so we still reach
                // MainMenu instead of being stuck on a black Game scene.
                try
                {
                    await _lobbyWrite.LeaveLobbyAndShutdownNetworkManagerAsync(_lobbyRead.CurrentActualLobby);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[{nameof(PauseMenuFlowCoordinator)}] LeaveLobbyAndShutdownNetworkManagerAsync threw — continuing to MainMenu regardless: {ex}");
                }

                // Shutdown() already unloaded the NGO-loaded Game scene; resync local scene bookkeeping.
                _networkSceneTransitioner.Value.ResetTransitionState();

                // Drop spawn data cached for this Game visit so it can't leak into the next session.
                _gameStartFlow.ResetForNewSession();

                // A forced end during the intro fade never fires OnSequenceCompleted, so the Blocked map
                // would stay on and InputManager would ignore the switch to UI. Idempotent.
                _inputWrite.Value.SetActionMapToUI();

                _gameStateWrite.ManuallySetState(GameState.MainMenu);
                await _sceneFlow.Value.TransitionToAsync(ScenesKeys.MainMenu);
            }
            catch (OperationCanceledException)
            {
                // Disposed before the delay/transition finished; nothing left to do.
            }
            finally
            {
                // In finally: the blackout's canvas outlives Game and once stayed at alpha 1 over a working
                // MainMenu in production, including on exception or cancel.
                ClearForcedDisconnectBlackout();

                // Always reveal what's under the return screen, even after a failed leave or transition.
                if (returnScreenShown && loadingScreen != null)
                    loadingScreen.EndReturnToMenuAsync(_cts.Token).Forget();

                // Always reset, or the next Game visit would be blocked forever.
                _isLeavingSession = false;
                _exitGate.Exit();
            }
        }

        // Idempotent; only acts when PlayForcedDisconnectSequence actually raised the blackout.
        private void ClearForcedDisconnectBlackout()
        {
            if (!_forcedDisconnectBlackoutActive) return;
            _forcedDisconnectBlackoutActive = false;

            if (_runtimeRegistry.TryGetFirst<LoadingScreenController>(out var loadingScreen))
                loadingScreen.ClearForcedDisconnectBlackout();
            else if (!AppQuitState.IsQuitting)
                Debug.LogWarning($"[{nameof(PauseMenuFlowCoordinator)}] LoadingScreenController not found during cleanup — blackout may remain stuck on screen.");

            // Symmetric rollback; cheaper than relying on the async scene unload.
            if (_pauseMenu != null)
                _pauseMenu.RestoreDefaultCanvasSortingOrder();
        }

        public void Dispose()
        {
            // Cancels only the delay phase. LeaveLobbyAndShutdownNetworkManagerAsync and TransitionToAsync
            // take no CancellationToken and will finish in the background if already started.
            _cts.Cancel();
            _cts.Dispose();

            DisposableExtensions.SafeDispose(ref _disposables, ref _subscriptionDisposables);
        }
    }
}