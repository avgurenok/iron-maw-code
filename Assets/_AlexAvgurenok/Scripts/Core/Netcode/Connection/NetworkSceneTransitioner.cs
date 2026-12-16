using Avgurenok.API;
using Avgurenok.Core;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Threading;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Drives NGO scene loading and exposes transition events to the rest of the system.
/// This is the ONLY class allowed to call NetworkManager.SceneManager.LoadScene —
/// the NGO-side counterpart to SceneFlowService (which handles local, non-networked
/// scene swaps). Game is always loaded Additive.
///
/// Persistent is NOT excluded from NGO Scene Management (unlike an earlier iteration
/// of this class that used VerifySceneBeforeLoading as a blacklist — that broke scene-
/// handle mapping for in-scene placed NetworkObjects like PlayerRegistry). Instead we
/// rely on ClientSynchronizationMode.Additive: NGO recognizes a scene the client already
/// has loaded and skips re-loading it, while still including it in scene-handle sync.
/// VerifySceneBeforeUnloading then protects Persistent specifically from ever being
/// unloaded by NGO's post-sync cleanup pass.
///
/// The host fades the loading screen in before NGO.SceneManager.LoadScene; clients fade in when their
/// own load of Game starts (HandleLoadStarted).
///
/// NetworkManager is one persistent object for the whole app, but NGO recreates
/// NetworkManager.SceneManager on every StartHost()/StartClient(). So the scene-manager
/// hook (VerifySceneBeforeUnloading, PostSynchronizationSceneUnloading, scene events) is
/// re-applied on every OnClientStarted/OnServerStarted, not only when Singleton changes;
/// otherwise a rejoin after visiting Game gets an unprotected SceneManager and reloads Persistent.
///
/// Scene-event subscription is intentionally decoupled from StartGameTransition():
/// that method is server-only (NGO requirement), but OnLoadComplete/OnLoadEventCompleted
/// exist for BOTH server and client.
/// </summary>
public class NetworkSceneTransitioner : INetworkSceneTransitioner, IDisposable, IInitializable
{
    public bool IsInitialized { get; private set; }
    public bool IsTransitioning { get; private set; }

    /// <summary>string — Scene Name. Fires locally on each client after their own load.</summary>
    public event Action<string> OnLocalTransitionCompleted;

    /// <summary>
    /// Fires on the host only when every client has finished loading the scene.
    /// Provides scene name, mode, loaded client IDs, and timed-out client IDs.
    /// </summary>
    public event Action<string,
        LoadSceneMode,
        List<ulong>,
        List<ulong>> OnAllClientsLoaded;

    /// <summary>
    /// Fires on THIS machine when its own local NetworkManager client
    /// connection drops — covers host crash, host-initiated shutdown, and any other
    /// transport-level disconnect (NGO's own auto-Shutdown() reaction to a dropped
    /// connection, see NetworkConnectionManager.DisconnectEventHandler). This is a
    /// DIFFERENT signal from ILobbyEventInterpreter.OnLobbyDestroyed/OnIWasKicked
    /// (Lobby Service REST/Wire events) — a host disappearing can hit the NGO
    /// transport layer well before or even without any corresponding Lobby Service
    /// notification ever arriving. Carries NetworkManager.DisconnectReason (may be
    /// empty string if the transport gave no reason).
    ///
    /// Fires for BOTH voluntary (our own LeaveLobbyAndShutdownNetworkManagerAsync)
    /// and involuntary disconnects — NGO's OnClientDisconnectCallback does not
    /// distinguish between them (see NGO Issue #2064: "always called, regardless of
    /// how the client got disconnected"). Consumers that already have their own
    /// "I'm leaving voluntarily" guard (see PauseMenuFlowCoordinator._isLeavingSession)
    /// must filter this out themselves — this event does not attempt that filtering,
    /// since NetworkSceneTransitioner has no visibility into who initiated the leave.
    /// </summary>
    public event Action<string> OnLocalClientUnexpectedDisconnect;

    private readonly Lazy<IClientKickingService> _kickingService =
        new(() => ServiceLocator.Resolve<IClientKickingService>());
    private readonly Lazy<ISceneFlowService> _sceneFlow =
        new(() => ServiceLocator.Resolve<ISceneFlowService>());

    private CancellationTokenSource _cancellationTokenSource = new();

    // Host: Game loads only after every machine's game SFX bank is settled (see GameSfxGate). Cancelled by a leave.
    private GameSfxGate _sfxGate;
    private CancellationTokenSource _gameLoadCts;

    // Guards against subscribing twice (HookNetworkManager + Server_StartGameTransition's
    // own SubscribeToSceneEvents call are both safe no-ops if already subscribed).
    private bool _sceneEventsSubscribed;

    // The SceneManager instance currently hooked. On a host, OnServerStarted and OnClientStarted
    // both fire for the same session with the same SceneManager; comparing by reference keeps the
    // second call from subscribing again (which caused double OnLoadEventCompleted -> double spawns).
    private NetworkSceneManager _hookedSceneManager;

    // Same guard for OnClientDisconnectCallback, which is a separate NGO delegate from scene events.
    private bool _disconnectCallbackSubscribed;

    // Must keep this exact delegate instance: unsubscribing with a new lambda would not remove it.
    private Action<ulong> _disconnectHandler;

    // On a host, OnLoadComplete and OnLoadEventCompleted arrive in no guaranteed order, so the
    // previous-scene unload is owned solely by HandleSingleClientLoaded (fires on every machine,
    // host included). Keyed by scene name rather than a bool, since pure clients have no hook to
    // reset it before a transition. ResetTransitionState() clears it on leave so the next Game
    // visit in the same app session still unloads MainMenu.
    private string _lastUnloadHandledForScene;

    // The NetworkManager instance we are subscribed to, in case Singleton is ever recreated.
    private NetworkManager _hookedManager;

    // Start events are subscribed once per NetworkManager instance; the re-hook itself runs on every event.
    private bool _startEventsSubscribed;

    public void Initialize()
    {
        if (IsInitialized) return;
        IsInitialized = true;

        _sfxGate = new GameSfxGate();
        WatchForNetworkManagerAsync(_cancellationTokenSource.Token).Forget();
    }

    /// <summary>
    /// Waits for NetworkManager.Singleton, then subscribes to its start events once; those
    /// subscriptions survive Shutdown()/restart on the same object. If Singleton is ever
    /// replaced by another object, the loop re-subscribes to the new instance.
    /// </summary>
    private async UniTaskVoid WatchForNetworkManagerAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await UniTask.WaitUntil(
                () => NetworkManager.Singleton != null
                    && NetworkManager.Singleton != _hookedManager,
                cancellationToken: ct);

            SubscribeToStartEvents(NetworkManager.Singleton);

            // Cheap safety net in case StartHost()/StartClient() already ran before we got here.
            if (NetworkManager.Singleton.SceneManager != null)
                HookCurrentSceneManager(NetworkManager.Singleton);

            await UniTask.WaitUntil(
                () => NetworkManager.Singleton != _hookedManager,
                cancellationToken: ct);
        }
    }

    /// <summary>
    /// Subscribes to start events on this nm, once per instance. Each event re-runs
    /// HookCurrentSceneManager() because NGO recreates the SceneManager on every start.
    /// </summary>
    private void SubscribeToStartEvents(NetworkManager nm)
    {
        _hookedManager = nm;

        if (_startEventsSubscribed) return;
        _startEventsSubscribed = true;

        nm.OnClientStarted += HandleNetworkStarted;
        nm.OnServerStarted += HandleNetworkStarted;
        // No OnHostStarted needed: a host fires both OnServerStarted and OnClientStarted,
        // and HookCurrentSceneManager is idempotent within one start.
    }

    private void HandleNetworkStarted() => HookCurrentSceneManager(_hookedManager);

    /// <summary>
    /// Runs on every OnClientStarted/OnServerStarted (twice per host session). Scene events are
    /// re-subscribed only when nm.SceneManager is a new instance. OnClientDisconnectCallback lives on
    /// the persistent NetworkManager, so the previous session's handler is explicitly removed.
    /// </summary>
    private void HookCurrentSceneManager(NetworkManager nm)
    {
        if (nm == null || nm.SceneManager == null) return;

        _hookedManager = nm;

        // New session vs. a repeated event of the same one, by SceneManager reference.
        bool isNewSceneManager = !ReferenceEquals(nm.SceneManager, _hookedSceneManager);

        if (isNewSceneManager)
        {
            _sceneEventsSubscribed = false;
            _hookedSceneManager = nm.SceneManager;
        }

        // Additive sync makes NGO skip scenes the client already has (Persistent is loaded by the
        // Bootstrapper) while keeping them in scene-handle sync. VerifySceneBeforeLoading is NOT used:
        // it excludes the scene from NGO entirely and breaks in-scene NetworkObjects (PlayerRegistry).
        // Server-only: clients receive this setting from the server during synchronization.
        if (nm.IsServer)
        {
            nm.SceneManager.SetClientSynchronizationMode(LoadSceneMode.Additive);
            _sfxGate?.EnsureServerHandler(nm);
        }

        // Must be set on every new SceneManager, or VerifySceneBeforeUnloading is never called.
        nm.SceneManager.PostSynchronizationSceneUnloading = true;
        nm.SceneManager.VerifySceneBeforeUnloading = VerifySceneForUnload;

        SubscribeToSceneEvents();

        // Transport-level disconnect hook (see OnLocalClientUnexpectedDisconnect). Remove the previous
        // session's handler first or it fires twice. The closure captures nm directly because
        // _hookedManager may already be clearing when the disconnect arrives.
        UnsubscribeOldDisconnectHandlerIfAny(nm);

        _disconnectHandler = clientId => HandleLocalClientDisconnect(nm, clientId);
        nm.OnClientDisconnectCallback += _disconnectHandler;
        _disconnectCallbackSubscribed = true;
    }

    /// <summary>
    /// Removes the previous session's OnClientDisconnectCallback handler. Separate from
    /// UnhookNetworkManager, which only runs when Singleton changes, never between sessions.
    /// </summary>
    private void UnsubscribeOldDisconnectHandlerIfAny(NetworkManager nm)
    {
        if (_disconnectHandler == null) return;
        nm.OnClientDisconnectCallback -= _disconnectHandler;
        _disconnectHandler = null;
    }

    private void UnhookNetworkManager(NetworkManager nm)
    {
        if (nm == null) return;

        // Without this, HandleNetworkStarted outlives Dispose() and NREs on the next start.
        if (_startEventsSubscribed)
        {
            nm.OnClientStarted -= HandleNetworkStarted;
            nm.OnServerStarted -= HandleNetworkStarted;
            _startEventsSubscribed = false;
        }

        if (nm.SceneManager != null && nm.SceneManager.VerifySceneBeforeUnloading == VerifySceneForUnload)
            nm.SceneManager.VerifySceneBeforeUnloading = null;

        UnsubscribeFromSceneEvents(nm);

        if (_disconnectCallbackSubscribed && _disconnectHandler != null)
        {
            nm.OnClientDisconnectCallback -= _disconnectHandler;
            _disconnectCallbackSubscribed = false;
            _disconnectHandler = null;
        }

        if (_hookedManager == nm)
            _hookedManager = null;
    }

    /// <summary>
    /// Called by NGO client-side only, after synchronization, before it unloads any
    /// locally-loaded scene that wasn't part of the server's synchronized set. Returning
    /// false keeps that scene loaded regardless. Persistent must never be unloaded by NGO —
    /// it's loaded and owned entirely by SceneFlowService/Bootstrapper, outside NGO's
    /// lifecycle, for the lifetime of the application.
    ///
    /// Signature confirmed against NGO source usage: takes only the Scene struct itself,
    /// not (int, string, Scene) as some older doc snippets implied.
    /// </summary>
    private static bool VerifySceneForUnload(Scene scene)
        => scene.name != ScenesKeys.Persistent;

    public void Dispose()
    {
        UnhookNetworkManager(_hookedManager);
        CTSExtensions.SafeCancelAndDispose(ref _gameLoadCts);
        CTSExtensions.SafeCancelAndDispose(ref _cancellationTokenSource);
        _sfxGate?.Dispose();
        _sfxGate = null;
    }

    /// <summary>
    /// Initiates the game-scene transition. Only the host may call this (NGO requirement).
    /// The screen goes black at once; the NGO load starts once every machine's game SFX bank is settled (GameSfxGate).
    /// Always Additive — Persistent (and, on the host's machine, MainMenu) stays loaded
    /// until every client's OnLoadEventCompleted confirms the swap, then we unload the
    /// previous UI scene via SceneFlowService.
    /// </summary>
    public void Server_StartGameTransition()
    {
        if (_hookedManager == null)
        {
            Debug.LogWarning("[Transitioner] NetworkManager not ready yet — cannot start transition.");
            return;
        }
        if (!_hookedManager.IsServer)
        {
            Debug.LogWarning("[Transitioner] Only the host can start a scene transition.");
            return;
        }
        if (IsTransitioning)
        {
            Debug.LogWarning("[Transitioner] Blocked: a transition is already in progress.");
            return;
        }

        TryFadeToBlack();

        IsTransitioning = true;

        SubscribeToSceneEvents();

        CTSExtensions.SafeCancelAndDispose(ref _gameLoadCts);
        _gameLoadCts = CancellationTokenSource.CreateLinkedTokenSource(_cancellationTokenSource.Token);
        LoadGameWhenSfxSettledAsync(_hookedManager, _gameLoadCts.Token).Forget();
    }

    private async UniTaskVoid LoadGameWhenSfxSettledAsync(NetworkManager nm, CancellationToken ct)
    {
        bool proceed;
        try
        {
            proceed = await _sfxGate.WaitAllSettledAsync(nm, ct);
        }
        catch (OperationCanceledException)
        {
            Debug.Log("[Transitioner] Game load cancelled while waiting for game SFX banks (session left).");
            return;
        }
        catch (Exception e)
        {
            // Never strand the crew on a black screen: log and load anyway.
            Debug.LogException(e);
            proceed = true;
        }

        if (!proceed || ct.IsCancellationRequested || nm == null || !nm.IsServer || nm.SceneManager == null || !IsTransitioning)
        {
            Debug.LogWarning("[Transitioner] Game load dropped: the session ended while waiting for game SFX banks.");
            IsTransitioning = false;
            return;
        }

        var status = nm.SceneManager.LoadScene(ScenesKeys.Game, LoadSceneMode.Additive);

        if (status != SceneEventProgressStatus.Started)
        {
            Debug.LogError($"[Transitioner] Scene load did not start: {status}");
            IsTransitioning = false;
        }
    }

    /// <summary>
    /// Host only: unloads Game on every machine through NGO, the session and the lobby stay up (the run was lost,
    /// the crew goes back to its form). Dynamic objects must be despawned first: NGO moves surviving NetworkObjects
    /// of an unloaded scene to DontDestroyOnLoad instead of destroying them. Each machine loads MainMenu itself
    /// once its Game is gone.
    /// </summary>
    public bool Server_StartReturnTransition()
    {
        if (_hookedManager == null || !_hookedManager.IsServer || _hookedManager.SceneManager == null)
        {
            Debug.LogError("[Transitioner] Return to the crew form refused: no running server.");
            return false;
        }

        Scene game = SceneManager.GetSceneByName(ScenesKeys.Game);
        if (!game.IsValid() || !game.isLoaded)
        {
            Debug.LogError("[Transitioner] Return to the crew form refused: Game is not loaded.");
            return false;
        }

        // The active scene must not be the one being unloaded, or new spawns in the menu would land in it.
        _sceneFlow.Value.SetActiveSceneImmediate(ScenesKeys.Persistent);
        SceneEventProgressStatus status = _hookedManager.SceneManager.UnloadScene(game);
        if (status != SceneEventProgressStatus.Started)
        {
            Debug.LogError($"[Transitioner] Game unload did not start: {status}");
            return false;
        }
        return true;
    }

    /// <summary>
    /// After a lost run brought this machine back to MainMenu inside the same session. Unlike ResetTransitionState,
    /// the scene events stay subscribed: a pure client has no other hook to re-subscribe before the next run.
    /// </summary>
    public void ResetAfterReturn()
    {
        IsTransitioning = false;
        _lastUnloadHandledForScene = null;
    }

    /// <summary>
    /// Resets IsTransitioning. Call on leaving the lobby/session: if Leave happens before
    /// OnLoadEventCompleted, the flag would otherwise stay true and silently block future transitions.
    /// </summary>
    public void ResetTransitionState()
    {
        IsTransitioning = false;
        CTSExtensions.SafeCancelAndDispose(ref _gameLoadCts);
        UnsubscribeFromSceneEvents();

        // Otherwise the next Game visit would skip unloading MainMenu (see the field comment).
        _lastUnloadHandledForScene = null;
    }

    private void SubscribeToSceneEvents()
    {
        if (_sceneEventsSubscribed) return;
        if (_hookedManager == null || _hookedManager.SceneManager == null) return;

        var sm = _hookedManager.SceneManager;
        sm.OnLoadEventCompleted += HandleAllClientsLoaded;
        sm.OnLoadComplete += HandleSingleClientLoaded;
        sm.OnLoad += HandleLoadStarted;
        _sceneEventsSubscribed = true;
    }

    private void UnsubscribeFromSceneEvents() => UnsubscribeFromSceneEvents(_hookedManager);

    private void UnsubscribeFromSceneEvents(NetworkManager nm)
    {
        if (!_sceneEventsSubscribed) return;
        if (nm == null || nm.SceneManager == null) return;

        var sm = nm.SceneManager;
        sm.OnLoadEventCompleted -= HandleAllClientsLoaded;
        sm.OnLoadComplete -= HandleSingleClientLoaded;
        sm.OnLoad -= HandleLoadStarted;
        _sceneEventsSubscribed = false;
    }

    private void HandleAllClientsLoaded(
        string sceneName,
        LoadSceneMode mode,
        List<ulong> completed,
        List<ulong> timedOut)
    {
        if (sceneName != ScenesKeys.Game) return;

        // Must happen synchronously BEFORE SpawnAllPlayers (via OnAllClientsLoaded): Spawn() moves the object
        // into the active scene, and spawning into Persistent would outlive Game. Idempotent and cheap, so
        // it is duplicated in HandleSingleClientLoaded; the expensive unload is not.
        _sceneFlow.Value.SetActiveSceneImmediate(sceneName);

        IsTransitioning = false;

        OnAllClientsLoaded?.Invoke(sceneName, mode, completed, timedOut);

        if (!NetcodeGuard.IsServer()) return;

        foreach (var id in timedOut)
        {
            Debug.LogWarning($"[Transitioner] Client {id} timed out loading scene — kicking.");
            _kickingService.Value.Server_KickPlayerAsync(id, cancellationToken: _cancellationTokenSource.Token)
                .Forget(e => Debug.LogWarning($"[Transitioner] Kick of timed-out client {id} failed: {e.Message}"));
        }
    }

    /// <summary>
    /// Fires on each machine when its own load of a scene starts. The host already faded in
    /// Server_StartGameTransition; a pure client learns about the Game load only here.
    /// </summary>
    private void HandleLoadStarted(ulong clientId, string sceneName, LoadSceneMode mode, AsyncOperation operation)
    {
        if (sceneName != ScenesKeys.Game || !NetcodeGuard.IsLocalClient(clientId)) return;
        if (!NetcodeGuard.IsServer()) TryFadeToBlack();
    }

    /// <summary>
    /// Fires per-client when that specific client finishes loading — including on the
    /// host's own machine (the host IS also "a client" for OnLoadComplete purposes).
    /// This is now the SOLE owner of active-scene switching and previous-scene unload
    /// (see _lastUnloadHandledForScene) — HandleAllClientsLoaded only duplicates the
    /// cheap idempotent SetActiveScene call, never the unload.
    ///
    /// Subscription happens as soon as SceneManager is ready (see HookNetworkManager),
    /// so NGO's initial scene synchronization for the LOBBY scene also raises this event.
    /// We only care about the actual Game-scene transition — filter everything else out.
    /// </summary>
    private void HandleSingleClientLoaded(ulong clientId, string sceneName, LoadSceneMode mode)
    {
        if (!NetcodeGuard.IsLocalClient(clientId)) return;
        if (sceneName != ScenesKeys.Game) return;

        Debug.Log("[Transitioner] Local client loaded Game scene.");

        // Sole owner of the previous-scene unload (see _lastUnloadHandledForScene).
        // Read previous BEFORE SetActiveSceneImmediate, or it would already be "Game".
        if (_lastUnloadHandledForScene != sceneName)
        {
            _lastUnloadHandledForScene = sceneName;

            string previous = _sceneFlow.Value.CurrentSceneName;
            _sceneFlow.Value.SetActiveSceneImmediate(sceneName);

            if (!string.IsNullOrEmpty(previous) && previous != sceneName)
                _sceneFlow.Value.UnloadPreviousSceneAsync(previous, sceneName).Forget();
        }
        else
        {
            // HandleAllClientsLoaded may have set it already; idempotent, so set again just in case.
            _sceneFlow.Value.SetActiveSceneImmediate(sceneName);
        }

        OnLocalTransitionCompleted?.Invoke(sceneName);
    }

    /// <summary>
    /// Handles NGO OnClientDisconnectCallback, the only reliable early signal for both host crash
    /// and host shutdown; Lobby Service events may arrive later or never. On a client, clientId is
    /// always our own, but IsLocalClient is checked explicitly anyway.
    /// </summary>
    private void HandleLocalClientDisconnect(NetworkManager nm, ulong clientId)
    {
        if (!NetcodeGuard.IsLocalClient(clientId)) return;

        // Also fires on the host for its own Shutdown(); filtering voluntary leaves is the subscriber's job.
        string reason = nm != null ? nm.DisconnectReason : string.Empty;
        Debug.Log($"[Transitioner] Local client disconnected. Reason: '{reason}'");

        OnLocalClientUnexpectedDisconnect?.Invoke(reason);
    }

    private void TryFadeToBlack()
    {
        if (ServiceLocator.TryResolve<ILoadingScreenService>(out var ls))
            ls.FadeToBlack();
        else
            Debug.LogWarning("[Transitioner] ILoadingScreenService not found — skipping fade to black.");
    }
}