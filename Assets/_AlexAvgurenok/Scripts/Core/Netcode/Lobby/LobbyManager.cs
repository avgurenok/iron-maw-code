using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Unity.Netcode;
using Unity.Services.Lobbies;
using Unity.Services.Lobbies.Models;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// Owns the network session before and during the game: Auth -> Relay -> NGO -> Lobby.
    /// Cancellation: _lifetimeCts (manager lifetime, cancelled on destroy), _connectCts (current
    /// create/join/offline start with timeout, cancelled by leaving, passed down to NetworkManagerStarter),
    /// _sessionCts (live session, cancelled by leaving). Create/join/leave are serialized by _sessionGate;
    /// leaving cancels the pending connect before waiting on the gate, so it never waits out a slow connect.
    /// </summary>
    [DefaultExecutionOrder(50)]
    public class LobbyManager : MonoBehaviour, ILobbyReadService, ILobbyWriteService, IInitializable
    {
        [SerializeField, RequiredValue]
        private LobbySettingsSO _publicLobbySettings;
        [SerializeField, RequiredValue]
        private LobbySettingsSO _privateLobbySettings;
        [SerializeField, RequiredValue]
        private LobbySystemGlobalSettingsSO _globalSettings;
        [SerializeField, RequiredValue]
        private DevLaunchSettingsSO _devLaunchSettings;

        // Create: region pick (QoS up to ~11 s), up to 3 regions of Relay allocation with retries, host BIND, CreateLobby.
        private static readonly TimeSpan CREATE_TIMEOUT = TimeSpan.FromSeconds(90);
        // Join: JoinLobby + Relay join + NGO connect (up to 3 x 25 s attempts in NetworkManagerStarter).
        private static readonly TimeSpan JOIN_TIMEOUT = TimeSpan.FromSeconds(90);
        private static readonly TimeSpan OFFLINE_START_TIMEOUT = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan INIT_TIMEOUT = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan LIST_REFRESH_TIMEOUT = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan LOBBY_UPDATE_TIMEOUT = TimeSpan.FromSeconds(5);
        // Best-effort cloud leave; the player is staring at a loading screen.
        private static readonly TimeSpan CLOUD_LEAVE_TIMEOUT = TimeSpan.FromSeconds(8);

        // Semaphores are never disposed: disposing during another WaitAsync/Release breaks the leave flow.
        private readonly SemaphoreSlim _sessionGate = new(1, 1);   // create / join / offline / leave
        private readonly SemaphoreSlim _listGate = new(1, 1);      // lobby list only

        private readonly CancellationTokenSource _lifetimeCts = new();
        private CancellationTokenSource _connectCts;
        private bool _connectCancelRequested;
        private CancellationTokenSource _sessionCts;

        // Not UniTask.Preserve(): PauseMenu and LobbyFlow may await the same leave concurrently.
        private UniTaskCompletionSource _leave;

        // Events (ILobbyReadOnlyService)
        public event Action<Lobby> OnLobbyCreated;
        public event Action<Lobby> OnLobbyJoined;
        public event Action<string> OnUnexpectedProblem;
        public event Action<Exception> OnException;
        public event Action<List<Lobby>> OnLobbyListRefreshed;
        public event Action<ILobbyUpdater> UpdateServiceInitialized;

        public event Action OnResetForNewSessionWhenLeavingLobby;

        ILobbyUpdater ILobbyWriteService.LobbyUpdateService => LobbyUpdateService;
        public LobbySessionState SessionState { get; private set; } = LobbySessionState.Idle;
        public Lobby CurrentActualLobby => _lobbyEventInterpreter.Value.CurrentActualLobby;
        public string NetcodeNickname => CurrentActualLobby?.Data?.GetValueOrDefault(Keys.Nickname)?.Value;
        public string AuthenticatorPlayerId => _authenticator.Value.PlayerId;

        public double LastTimeLobbyListRefreshedSeconds { get; private set; } = 1000.0;
        public System.Diagnostics.Stopwatch TimerFromLastLobbyListRefreshing { get; private set; } = new System.Diagnostics.Stopwatch();

        private readonly Lazy<IAuthenticator> _authenticator = new(() =>
        ServiceLocator.Resolve<IAuthenticator>());

        private readonly Lazy<ILobbyGenerator> _lobbyGenerator = new(() =>
        ServiceLocator.Resolve<ILobbyGenerator>());

        private readonly Lazy<ILobbyQueryService> _queryService = new(() =>
        ServiceLocator.Resolve<ILobbyQueryService>());

        private readonly Lazy<ILobbyStateService> _lobbyStateService = new(() =>
        ServiceLocator.Resolve<ILobbyStateService>());

        private readonly Lazy<ILobbyEventInterpreter> _lobbyEventInterpreter = new(() =>
        ServiceLocator.Resolve<ILobbyEventInterpreter>());

        private readonly Lazy<INetworkManagerStarter> _networkManagerStarter = new(() =>
        ServiceLocator.Resolve<INetworkManagerStarter>());

        private readonly Lazy<IRuntimeRegistry> _runtimeRegistry = new(() =>
    ServiceLocator.Resolve<IRuntimeRegistry>());

        private readonly Lazy<IConnectionWatchdogService> _connectionWatchdog = new(() =>
    ServiceLocator.Resolve<IConnectionWatchdogService>());

        private readonly Lazy<IVoiceMixerService> _voiceMixerService = new(() => ServiceLocator.Resolve<IVoiceMixerService>());
        private readonly Lazy<IDitherFxService> _ditherFxService = new(() => ServiceLocator.Resolve<IDitherFxService>());
        private IGlitchFxService _glitchFxService = null;
        private IVoiceChatVolumeService _voiceChatVolume = null;

        private readonly CompositeDisposable _subscriptions = new CompositeDisposable();

        internal LobbyUpdateService LobbyUpdateService;
        private bool _destroyed;

        public bool IsInitialized { get; private set; } = false;

        public void Initialize()
        {
            if (IsInitialized) return;
            IsInitialized = true;

            _subscriptions.Add(_runtimeRegistry.Value.Subscribe<IGlitchFxService>(Attach, Detach));
            _subscriptions.Add(_runtimeRegistry.Value.Subscribe<IVoiceChatVolumeService>(AttachVoice, DetachVoice));

            // Warm up sign-in early; it is single-flight, so Create/Join just join it without _sessionGate.
            WarmUpServicesAsync().Forget();

            void Attach(IGlitchFxService service) => _glitchFxService = service;
            void Detach(IGlitchFxService service) => _glitchFxService = null;
            void AttachVoice(IVoiceChatVolumeService service) => _voiceChatVolume = service;
            void DetachVoice(IVoiceChatVolumeService service) => _voiceChatVolume = null;
        }

        private async UniTaskVoid WarmUpServicesAsync()
        {
            using var cts = CTSExtensions.CreateTimeoutCts(INIT_TIMEOUT, _lifetimeCts.Token);
            try
            {
                await _authenticator.Value.EnsureServicesInitializedAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                if (!_lifetimeCts.IsCancellationRequested)
                    RaiseError("Initialization timed out");
            }
            catch (Exception ex)
            {
                RaiseError(ex);
            }
        }

        public async UniTask CreateOpenLobbyAsync(string lobbyName, string nickname)
            => await CreateLobbyAsync(lobbyName, false, nickname, null);
        public async UniTask CreateFullPrivateLobbyAsync(string lobbyName, string nickname)
            => await CreateLobbyAsync(lobbyName, true, nickname, null);
        public async UniTask CreatePasswordLobbyAsync(string lobbyName, string nickname, string password)
            => await CreateLobbyAsync(lobbyName, false, nickname, password);

        private async UniTask CreateLobbyAsync(string lobbyName, bool isPrivate, string nickname, string password)
        {
            if (string.IsNullOrWhiteSpace(nickname))
            {
                RaiseError("Nickname is required");
                throw new ArgumentNullException(nameof(nickname));
            }

            LobbySettingsSO lobbySettings = isPrivate ? _privateLobbySettings : _publicLobbySettings;
            string finalLobbyName = string.IsNullOrWhiteSpace(lobbyName)
                ? $"{lobbySettings.DefaultLobbyNamePrefix}_{UnityEngine.Random.Range(1000, 9999)}"
                : lobbyName;
            bool withPassword = !isPrivate && !string.IsNullOrWhiteSpace(password);

            await RunConnectAsync("Create lobby", CREATE_TIMEOUT, async ct =>
            {
                Lobby lobby;
                if (withPassword)
                {
                    lobby = await _lobbyGenerator.Value.CreatePasswordLobbyAndHostAsync(
                        finalLobbyName, lobbySettings.MaxPlayers, nickname, password, ct);
                    Debug.Log("Created password-protected lobby");
                }
                else
                {
                    lobby = await _lobbyGenerator.Value.CreateLobbyAndHostAsync(
                        finalLobbyName, lobbySettings.MaxPlayers, nickname, lobbySettings.IsPrivate, ct);
                    Debug.Log(lobbySettings.IsPrivate ? "Created private lobby without password" : "Created public lobby without password");
                }
                return lobby;
            }, lobby => OnLobbyCreated?.Invoke(lobby));
        }

        public UniTask JoinLobbyByCodeAsync(string lobbyCode, string nickname)
            => JoinLobbyCoreAsync(lobbyCode, true, nickname, null);
        public UniTask JoinLobbyByIdAsync(string lobbyId, string nickname)
            => JoinLobbyCoreAsync(lobbyId, false, nickname, null);
        public UniTask JoinPasswordLobbyByIdAsync(string lobbyId, string nickname, string password)
            => JoinLobbyCoreAsync(lobbyId, false, nickname, password);

        private async UniTask JoinLobbyCoreAsync(string lobbyIdOrCode, bool isCode, string nickname, string password)
        {
            if (string.IsNullOrWhiteSpace(nickname))
            {
                RaiseError("Nickname is required");
                return;
            }

            await RunConnectAsync("Join lobby", JOIN_TIMEOUT, ct =>
            {
                if (isCode)
                    return _lobbyGenerator.Value.JoinLobbyByCodeAndConnectAsync(lobbyIdOrCode, nickname, ct);
                if (string.IsNullOrWhiteSpace(password))
                    return _lobbyGenerator.Value.JoinLobbyByIdAndConnectAsync(lobbyIdOrCode, nickname, ct);
                return _lobbyGenerator.Value.JoinPasswordLobbyByIdAndConnectAsync(lobbyIdOrCode, nickname, password, ct);
            }, lobby => OnLobbyJoined?.Invoke(lobby));
        }

        /// <summary>
        /// Shared create/join scaffold with full rollback on failure. Throws TimeoutException on timeout,
        /// OperationCanceledException when cancelled by leaving (silently), the original exception otherwise.
        /// </summary>
        private async UniTask RunConnectAsync(string operation, TimeSpan timeout,
            Func<CancellationToken, UniTask<Lobby>> connect, Action<Lobby> onConnected)
        {
            ThrowIfDestroyed();
            await _sessionGate.WaitAsync(_lifetimeCts.Token);

            var connectCts = CTSExtensions.CreateTimeoutCts(timeout, _lifetimeCts.Token);
            // Set before the first await so a leave during the old-session teardown can cancel this.
            _connectCts = connectCts;
            _connectCancelRequested = false;
            Lobby lobby = null;
            try
            {
                var ct = connectCts.Token;
                try
                {
                    // A leftover session would leave NGO listening and the interpreter on another lobby.
                    if (SessionState != LobbySessionState.Idle)
                        await TeardownSessionAsync(CurrentActualLobby);
                    SessionState = LobbySessionState.Connecting;
                    ct.ThrowIfCancellationRequested();

                    await _authenticator.Value.EnsureServicesInitializedAsync(ct);
                    lobby = await connect(ct);
                    if (lobby == null)
                        throw new InvalidOperationException($"{operation}: lobby service returned no lobby.");

                    await StartSessionAsync(lobby, ct);

                    // Retry Shutdowns raise a stale HostLost in the watchdog; the session is healthy, so drop it.
                    _connectionWatchdog.Value.TryConsumePendingSessionEnd(out _);
                    SessionState = LobbySessionState.InLobby;
                }
                catch (Exception ex)
                {
                    bool cancelledByOwner = _connectCancelRequested || _lifetimeCts.IsCancellationRequested;
                    Exception toThrow = ex is OperationCanceledException && !cancelledByOwner
                        ? new TimeoutException($"{operation} timed out after {timeout.TotalSeconds:0} s.", ex)
                        : ex;

                    Debug.LogWarning($"[{nameof(LobbyManager)}] {operation} failed: {toThrow.GetType().Name}: {toThrow.Message}");
                    await TeardownSessionAsync(lobby);

                    if (toThrow is OperationCanceledException)
                        throw; // Cancelled by leaving: no error popup.
                    RaiseError(toThrow);
                    if (ReferenceEquals(toThrow, ex)) throw;
                    throw toThrow;
                }
            }
            finally
            {
                if (ReferenceEquals(_connectCts, connectCts))
                    _connectCts = null;
                connectCts.Dispose();
                _sessionGate.Release();
            }

            try
            {
                onConnected?.Invoke(lobby);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
        }

        /// <summary>
        /// Starts the local session on top of connected Lobby + NGO: update service, PlayerRegistry wait, identity announce.
        /// </summary>
        private async UniTask StartSessionAsync(Lobby lobby, CancellationToken ct)
        {
            StopUpdateService();
            CTSExtensions.SafeCancelAndDispose(ref _sessionCts);
            _sessionCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);

            LobbyUpdateService = new LobbyUpdateService(_lobbyEventInterpreter.Value, lobby, lobby.Id);
            await LobbyUpdateService.StartAsync(ct);

            IPlayerRegistry playerRegistry = await WaitForNetworkSessionAsync(ct);
            playerRegistry.AnnounceIdentityServerRpc(
                new Unity.Collections.FixedString64Bytes(_authenticator.Value.PlayerId));
            LobbyUpdateService.ForceUpdatePlayerRegistry();

            UpdateServiceInitialized?.Invoke(LobbyUpdateService);
        }

        /// <summary>
        /// Waits for a connected NGO client and an active PlayerRegistry; throws immediately if NGO goes down.
        /// </summary>
        private async UniTask<IPlayerRegistry> WaitForNetworkSessionAsync(CancellationToken ct)
        {
            await UniTask.WaitUntil(() => NetcodeGuard.IsClientConnected() || IsNetworkDown(),
                PlayerLoopTiming.Update, ct);
            if (!NetcodeGuard.IsClientConnected())
                throw new InvalidOperationException("Network connection dropped while entering the lobby.");

            IPlayerRegistry playerRegistry = null;
            await UniTask.WaitUntil(() => (TryGetPlayerRegistry(out playerRegistry) && playerRegistry.IsActive) || IsNetworkDown(),
                PlayerLoopTiming.Update, ct);
            if (playerRegistry == null || !playerRegistry.IsActive)
                throw new InvalidOperationException("Network connection dropped before the player registry spawned.");

            return playerRegistry;
        }

        private static bool IsNetworkDown()
        {
            var nm = NetworkManager.Singleton;
            return nm == null || !nm.IsListening || nm.ShutdownInProgress;
        }

        /// <summary>
        /// Local NGO host without Lobby/Relay/Auth: the dev offline start, the menu-restart cheat and Quick
        /// Dispatch's last resort. With no lobby bridge, the player's PlayerRegistry entry is written here as
        /// the bridge would. CurrentActualLobby stays null.
        /// </summary>
        public async UniTask StartOfflineHostAsync(string nickname)
        {
            // Not tied to the OfflineNetcode flag: the cheat and Quick Dispatch start one from an online boot too.
            if (!DevLaunchSettingsSO.SoloHostSupported)
                throw new InvalidOperationException($"[{nameof(LobbyManager)}] Offline host is not supported on this platform.");

            ThrowIfDestroyed();
            await _sessionGate.WaitAsync(_lifetimeCts.Token);
            var connectCts = CTSExtensions.CreateTimeoutCts(OFFLINE_START_TIMEOUT, _lifetimeCts.Token);
            _connectCts = connectCts;
            _connectCancelRequested = false;
            try
            {
                var ct = connectCts.Token;
                if (SessionState != LobbySessionState.Idle)
                    await TeardownSessionAsync(CurrentActualLobby);
                SessionState = LobbySessionState.Connecting;
                ct.ThrowIfCancellationRequested();

                ServiceLocator.Resolve<IWorldSeedService>().CreateNewSeed();
                await _networkManagerStarter.Value.StartOfflineHostAsync(_devLaunchSettings.OfflinePort, ct);

                IPlayerRegistry playerRegistry = await WaitForNetworkSessionAsync(ct);

                // Sign-in may be exactly what failed (Quick Dispatch fallback): any stable local id will do.
                string playerId = SafeAuthenticatorPlayerId() ?? _offlinePlayerId;
                playerRegistry.Server_UpdateLobbyData(new PlayerInfo
                {
                    LobbyPlayerId = playerId,
                    Nickname = PlayerInfo.ToFixedNickname(nickname),
                    ColorIndex = 0,
                    IsReady = true,
                    BestMeters = LocalBestMeters(),
                    HasBestMeters = true,
                    HairColor = ServiceLocator.Resolve<IPlayerLocalProfile>().HairColor,
                    HasHairColor = true,
                });
                playerRegistry.AnnounceIdentityServerRpc(new Unity.Collections.FixedString64Bytes(playerId));

                CTSExtensions.SafeCancelAndDispose(ref _sessionCts);
                _sessionCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
                _connectionWatchdog.Value.TryConsumePendingSessionEnd(out _);
                SessionState = LobbySessionState.InLobby;
                Debug.Log($"[{nameof(LobbyManager)}] OFFLINE host ready: {playerId} nick={nickname}");
            }
            catch (Exception ex)
            {
                await TeardownSessionAsync(null);
                if (ex is not OperationCanceledException)
                    RaiseError(ex);
                throw;
            }
            finally
            {
                if (ReferenceEquals(_connectCts, connectCts))
                    _connectCts = null;
                connectCts.Dispose();
                _sessionGate.Release();
            }
        }

        /// <summary>
        /// Dev only (MPPM loopback crew): joins the main editor's offline host on 127.0.0.1. The host pre-registers this
        /// playerId's PlayerInfo (MppmDevCrew), so the client only announces its identity, as after a Relay join.
        /// </summary>
        public async UniTask JoinLoopbackHostAsync(string playerId)
        {
            if (!DevLaunchSettingsSO.SoloHostSupported)
                throw new InvalidOperationException($"[{nameof(LobbyManager)}] Loopback join is not supported on this platform.");

            ThrowIfDestroyed();
            await _sessionGate.WaitAsync(_lifetimeCts.Token);
            var connectCts = CTSExtensions.CreateTimeoutCts(OFFLINE_START_TIMEOUT, _lifetimeCts.Token);
            _connectCts = connectCts;
            _connectCancelRequested = false;
            try
            {
                var ct = connectCts.Token;
                if (SessionState != LobbySessionState.Idle)
                    await TeardownSessionAsync(CurrentActualLobby);
                SessionState = LobbySessionState.Connecting;
                ct.ThrowIfCancellationRequested();

                await _networkManagerStarter.Value.StartLoopbackClientAsync(_devLaunchSettings.OfflinePort, ct);
                IPlayerRegistry playerRegistry = await WaitForNetworkSessionAsync(ct);
                playerRegistry.AnnounceIdentityServerRpc(new Unity.Collections.FixedString64Bytes(playerId));

                CTSExtensions.SafeCancelAndDispose(ref _sessionCts);
                _sessionCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
                _connectionWatchdog.Value.TryConsumePendingSessionEnd(out _);
                SessionState = LobbySessionState.InLobby;
                Debug.Log($"[{nameof(LobbyManager)}] LOOPBACK client joined: {playerId}");
            }
            catch (Exception ex)
            {
                await TeardownSessionAsync(null);
                if (ex is not OperationCanceledException)
                    RaiseError(ex);
                throw;
            }
            finally
            {
                if (ReferenceEquals(_connectCts, connectCts))
                    _connectCts = null;
                connectCts.Dispose();
                _sessionGate.Release();
            }
        }

        private readonly string _offlinePlayerId = "solo_" + Guid.NewGuid().ToString("N").Substring(0, 12);

        // The offline host has no lobby data, so its longest distance goes straight into the registry.
        private static int LocalBestMeters() =>
            ServiceLocator.TryResolve(out IPlayerStatsService stats) ? stats.Current.PublicBestMeters : 0;

        private string SafeAuthenticatorPlayerId()
        {
            try { return string.IsNullOrEmpty(_authenticator.Value.PlayerId) ? null : _authenticator.Value.PlayerId; }
            catch { return null; }
        }

        public UniTask LeaveLobbyAndShutdownNetworkManagerAsync(Lobby lobby)
        {
            // Single-flight: a second call awaits the same leave, so callers never proceed before NGO/lobby close.
            if (_leave != null)
                return _leave.Task;

            var leave = new UniTaskCompletionSource();
            _leave = leave;
            RunLeaveAsync(leave, lobby).Forget();
            return leave.Task;
        }

        private async UniTaskVoid RunLeaveAsync(UniTaskCompletionSource leave, Lobby lobby)
        {
            try
            {
                await LeaveCoreAsync(lobby);
                leave.TrySetResult();
            }
            catch (Exception ex)
            {
                leave.TrySetException(ex);
            }
            finally
            {
                if (_leave == leave) _leave = null;
            }
        }

        private async UniTask LeaveCoreAsync(Lobby lobby)
        {
            // Cancel first, then wait on the gate, or leave would queue behind a minute-long connect.
            CancelPendingConnect();
            CTSExtensions.SafeCancel(_sessionCts);

            await _sessionGate.WaitAsync();
            try
            {
                // Idle with no lobby: the cancelled connect already rolled back; the passed lobby is stale.
                if (SessionState == LobbySessionState.Idle && CurrentActualLobby == null)
                {
                    await TryShutdownNetworkManagerAsync();
                    _connectionWatchdog.Value.TryConsumePendingSessionEnd(out _);
                    return;
                }

                SessionState = LobbySessionState.Leaving;
                await TeardownSessionAsync(lobby ?? CurrentActualLobby);
            }
            catch (Exception ex)
            {
                // Never throw: callers send the player to the menu regardless.
                Debug.LogWarning($"[{nameof(LobbyManager)}] Leave finished with an error: {ex}");
                RaiseError(ex.Message);
            }
            finally
            {
                SessionState = LobbySessionState.Idle;
                _sessionGate.Release();
            }
        }

        private void CancelPendingConnect()
        {
            if (_connectCts == null) return;
            _connectCancelRequested = true;
            CTSExtensions.SafeCancel(_connectCts);
        }

        /// <summary>
        /// Full session teardown; idempotent and never throws. Order: local services (so our own leave
        /// doesn't echo back as a kick) -> NGO -> cloud (best-effort, timed) -> local lobby state.
        /// </summary>
        private async UniTask TeardownSessionAsync(Lobby lobby)
        {
            StopUpdateService();
            try { _lobbyGenerator.Value.StopHeartbeat(); }
            catch (Exception ex) { Debug.LogWarning($"[{nameof(LobbyManager)}] Teardown: StopHeartbeat failed: {ex}"); }
            CTSExtensions.SafeCancelAndDispose(ref _sessionCts);

            ResetSessionSubsystems();
            Debug.Log($"[{nameof(LobbyManager)}] — [{nameof(TeardownSessionAsync)}] The states of the game components have been successfully reset.");

            await TryShutdownNetworkManagerAsync();

            // Offline mode never had a lobby.
            if (lobby != null && !_devLaunchSettings.OfflineNetcode)
            {
                // Not linked to _lifetimeCts: on app close, the lobby leave is exactly what must go out.
                using var cts = CTSExtensions.CreateTimeoutCts(CLOUD_LEAVE_TIMEOUT);
                try
                {
                    await _lobbyGenerator.Value.LeaveLobbyAsync(lobby, cts.Token);
                }
                catch (OperationCanceledException)
                {
                    Debug.LogWarning($"[{nameof(LobbyManager)}] Leaving lobby {lobby.Id} timed out — Lobby will drop us by the Relay allocation binding.");
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[{nameof(LobbyManager)}] Leaving lobby {lobby.Id} failed: {ex.Message}");
                }
            }

            try { _lobbyEventInterpreter.Value.Reset(); }
            catch (Exception ex) { Debug.LogWarning($"[{nameof(LobbyManager)}] Teardown: lobby event interpreter reset failed: {ex}"); }

            // Voluntary leave: any session-end reason raised along the way must not leak into the next session.
            try { _connectionWatchdog.Value.TryConsumePendingSessionEnd(out _); }
            catch (Exception ex) { Debug.LogWarning($"[{nameof(LobbyManager)}] Teardown: connection watchdog reset failed: {ex}"); }

            if (SessionState != LobbySessionState.Leaving)
                SessionState = LobbySessionState.Idle;
        }

        private void StopUpdateService()
        {
            var service = LobbyUpdateService;
            LobbyUpdateService = null;
            if (service == null) return;
            service.Stop();
            service.Dispose();
        }

        private void ResetSessionSubsystems()
        {
            try { OnResetForNewSessionWhenLeavingLobby?.Invoke(); } catch (Exception ex) { Debug.LogException(ex); }

            // Always reset IsTransitioning, or Server_StartGameTransition() silently no-ops after an early leave.
            try
            {
                ServiceLocator.TryResolve<INetworkSceneTransitioner>(out var networkSceneTransitioner);
                networkSceneTransitioner?.ResetTransitionState();
                _voiceMixerService.Value?.ResetForNewSession();
                _ditherFxService.Value?.ResetForNewSession();
                _glitchFxService?.ResetForNewSession();
                _voiceChatVolume?.ResetForNewSession();
            }
            catch (Exception ex)
            {
                // On exiting Play Mode the Bootstrapper may have already cleared ServiceLocator.
                Debug.LogWarning($"[{nameof(LobbyManager)}] Session subsystems reset failed: {ex.Message}");
            }
        }

        public async UniTask UpdateReadinessThreadSafeAsync(Func<bool, bool> updateFunc)
        {
            // No _sessionGate: LobbyStateService serializes SetReadyAsync itself. The session token
            // lets leaving cancel a send pending on cooldown.
            var lobby = CurrentActualLobby;
            var sessionCts = _sessionCts;
            if (SessionState != LobbySessionState.InLobby || lobby == null || sessionCts == null)
            {
                RaiseError("Lobby is not initialized");
                return;
            }

            try
            {
                var ct = sessionCts.Token;
                await _authenticator.Value.EnsureServicesInitializedAsync(ct);
                bool oldReadyState = _lobbyStateService.Value.IsPlayerReady(lobby, AuthenticatorPlayerId);
                bool newReadyState = updateFunc(oldReadyState);
                await _lobbyStateService.Value.SetReadyAsync(lobby.Id, AuthenticatorPlayerId, newReadyState, ct);
            }
            catch (OperationCanceledException)
            {
                throw; // Session closed; not an error.
            }
            catch (Exception ex)
            {
                RaiseError(ex);
                throw;
            }
        }

        public bool IsPlayerReady(Lobby lobby, string playerId)
        {
            return _lobbyStateService.Value.IsPlayerReady(lobby, playerId);
        }

        public bool AreAllPlayersReady(Lobby lobby)
        {
            return _lobbyStateService.Value.AreAllPlayersReady(lobby);
        }

        public async UniTask RefreshLobbyListAsync()
        {
            // Separate gate so list refreshes never queue behind a connect.
            // A refresh already in flight will deliver its result via the event, so don't queue another.
            if (!_listGate.Wait(0))
                return;

            try
            {
                if (TimerFromLastLobbyListRefreshing.IsRunning)
                    LastTimeLobbyListRefreshedSeconds = TimerFromLastLobbyListRefreshing.Elapsed.TotalSeconds;
                else TimerFromLastLobbyListRefreshing.Restart();

                if (LastTimeLobbyListRefreshedSeconds < _globalSettings.MinimumLobbyListRefreshCooldownSeconds)
                {
                    RaiseError($"Lobby list refresh is on cooldown. Please wait {(_globalSettings.MinimumLobbyListRefreshCooldownSeconds - LastTimeLobbyListRefreshedSeconds):F1} seconds.");
                    return;
                }

                using var cts = CTSExtensions.CreateTimeoutCts(LIST_REFRESH_TIMEOUT, _lifetimeCts.Token);
                try
                {
                    await _authenticator.Value.EnsureServicesInitializedAsync(cts.Token);
                    var options = new QueryLobbiesOptions { Count = _globalSettings.MaxLobbyQueryResults };
                    var result = await _queryService.Value.QueryLobbiesAsync(options, cts.Token);
                    OnLobbyListRefreshed?.Invoke(FilterJoinable(result.Lobbies));
                }
                catch (OperationCanceledException) when (!_lifetimeCts.IsCancellationRequested)
                {
                    // Network/throttled background tab, not a defect: warning only (the UI still gets OnException).
                    var timeout = new TimeoutException("Lobby list request timed out.");
                    OnException?.Invoke(timeout);
                    throw timeout;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    RaiseError(ex);
                    throw;
                }
                finally
                {
                    TimerFromLastLobbyListRefreshing.Restart();
                }
            }
            finally
            {
                _listGate.Release();
            }
        }

        /// <summary>
        /// One quiet query for matchmaking: no error events, no cooldown error (waits the cooldown out instead).
        /// Throws on timeout, cancellation or service errors; the caller decides what that means.
        /// </summary>
        public async UniTask<List<Lobby>> QueryJoinableLobbiesAsync(TimeSpan timeout, CancellationToken ct)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetimeCts.Token);
            using var cts = CTSExtensions.CreateTimeoutCts(timeout, linked.Token);
            double sinceLast = TimerFromLastLobbyListRefreshing.IsRunning ? TimerFromLastLobbyListRefreshing.Elapsed.TotalSeconds : double.MaxValue;
            double wait = _globalSettings.MinimumLobbyListRefreshCooldownSeconds - sinceLast;
            if (wait > 0)
                await UniTask.Delay(TimeSpan.FromSeconds(wait), DelayType.Realtime, PlayerLoopTiming.Update, cts.Token);

            try
            {
                await _authenticator.Value.EnsureServicesInitializedAsync(cts.Token);
                var options = new QueryLobbiesOptions { Count = _globalSettings.MaxLobbyQueryResults };
                var result = await _queryService.Value.QueryLobbiesAsync(options, cts.Token);
                return FilterJoinable(result.Lobbies);
            }
            finally
            {
                TimerFromLastLobbyListRefreshing.Restart();
            }
        }

        /// <summary>
        /// Drops lobbies nobody can join: locked (run started), full, or so old that the host's idle close
        /// must have failed (crashed host; the lobby only lingers until its heartbeat runs out).
        /// </summary>
        private List<Lobby> FilterJoinable(List<Lobby> lobbies)
        {
            if (lobbies == null) return new List<Lobby>();
            TimeSpan staleAfter = _globalSettings.HostIdleLimit + TimeSpan.FromMinutes(2);
            return lobbies.Where(l => l != null && !l.IsLocked && LobbyFacts.HasFreeSeat(l) && LobbyFacts.Age(l) < staleAfter).ToList();
        }

        /// <summary>Host only, best-effort: a started run takes no newcomers and leaves the crew list.</summary>
        public async UniTask LockLobbyForRunAsync()
        {
            // The run start loads a heavy scene; a frame hitch can expire the timeout on a request that was fine. Lock is idempotent, so retry once.
            var options = new UpdateLobbyOptions { IsLocked = true };
            if (await UpdateOwnLobbyQuietlyAsync(options, "lock for the run")) return;
            if (_lifetimeCts.IsCancellationRequested) return;
            await UpdateOwnLobbyQuietlyAsync(options, "lock for the run (retry)");
        }

        /// <summary>
        /// Host only, best-effort: the run was lost and the crew is back on its form, so the lobby takes newcomers again
        /// (within its original rules: a password stays) and its age restarts for the list and the idle close.
        /// </summary>
        public async UniTask ReopenLobbyAfterRunAsync()
        {
            var options = new UpdateLobbyOptions
            {
                IsLocked = false,
                Data = new Dictionary<string, DataObject>
                {
                    { Keys.ReopenedAt, new DataObject(DataObject.VisibilityOptions.Public, DateTime.UtcNow.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture)) },
                },
            };
            if (await UpdateOwnLobbyQuietlyAsync(options, "reopen after the run")) return;
            if (_lifetimeCts.IsCancellationRequested) return;
            await UpdateOwnLobbyQuietlyAsync(options, "reopen after the run (retry)");
        }

        /// <summary>Host only, best-effort: tells members why the lobby is about to be deleted (Keys.CloseReason).</summary>
        public async UniTask AnnounceLobbyCloseAsync(string reason) => await UpdateOwnLobbyQuietlyAsync(new UpdateLobbyOptions
        {
            Data = new Dictionary<string, DataObject>
            {
                { Keys.CloseReason, new DataObject(DataObject.VisibilityOptions.Public, reason) },
            },
        }, $"announce close ({reason})");

        /// <summary>Returns false only when the update was attempted and failed; nothing-to-do counts as success.</summary>
        private async UniTask<bool> UpdateOwnLobbyQuietlyAsync(UpdateLobbyOptions options, string what)
        {
            Lobby lobby = CurrentActualLobby;
            if (lobby == null || _devLaunchSettings.OfflineNetcode || lobby.HostId != SafeAuthenticatorPlayerId()) return true;

            using var cts = CTSExtensions.CreateTimeoutCts(LOBBY_UPDATE_TIMEOUT, _lifetimeCts.Token);
            try
            {
                await LobbyService.Instance.UpdateLobbyAsync(lobby.Id, options).AsUniTask().AttachExternalCancellation(cts.Token);
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[{nameof(LobbyManager)}] Lobby {lobby.Id}: failed to {what}: {ex.Message}");
                return false;
            }
        }

        private void RaiseError(Exception ex)
        {
            Debug.LogException(ex);
            OnException?.Invoke(ex);
        }
        private void RaiseError(string error)
        {
            Debug.LogWarning(error);
            OnUnexpectedProblem?.Invoke(error);
        }

        private void ThrowIfDestroyed()
        {
            if (_destroyed)
                throw new ObjectDisposedException(nameof(LobbyManager));
        }

        private void OnDestroy()
        {
            if (_destroyed) return;
            _destroyed = true;

            CTSExtensions.SafeCancel(_lifetimeCts);
            CTSExtensions.SafeCancel(_sessionCts);

            _subscriptions?.Dispose();
            StopUpdateService();
            try { _lobbyGenerator.Value.StopHeartbeat(); } catch { /* ServiceLocator already cleared */ }

            // Fire-and-forget cloud leave: the app is going away. On web tab close we never get here;
            // the Relay allocation binding cleans up instead (LobbyGenerator.BindClientAllocationToLobbyAsync).
            var lobby = SafeCurrentLobby();
            if (lobby != null && !_devLaunchSettings.OfflineNetcode)
            {
                try
                {
                    _lobbyGenerator.Value.LeaveLobbyAsync(lobby)
                        .Forget(e => Debug.LogWarning($"[{nameof(LobbyManager)}] Leave on shutdown failed: {e.Message}"));
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[{nameof(LobbyManager)}] Leave on shutdown failed: {ex.Message}");
                }
            }

            TryShutdownNetworkManagerAsync().Forget();
        }

        private Lobby SafeCurrentLobby()
        {
            try { return CurrentActualLobby; }
            catch { return null; }
        }

        private void OnApplicationQuit() => OnDestroy();

#if UNITY_EDITOR
        private void OnEnable()
        {
            UnityEditor.EditorApplication.playModeStateChanged += OnPlayModeChanged;
        }

        private void OnDisable()
        {
            UnityEditor.EditorApplication.playModeStateChanged -= OnPlayModeChanged;
        }

        private void OnPlayModeChanged(UnityEditor.PlayModeStateChange state)
        {
            if (state == UnityEditor.PlayModeStateChange.ExitingPlayMode)
                OnDestroy();
        }
#endif

        /// <summary>
        /// Shuts NetworkManager down and waits a few frames for UTP to release sockets, otherwise an
        /// immediate StartHost() can see a transitional IsListening/IsServer.
        /// </summary>
        private async UniTask TryShutdownNetworkManagerAsync()
        {
            try
            {
                var nm = Unity.Netcode.NetworkManager.Singleton;
                if (nm != null && (nm.IsListening || nm.IsConnectedClient))
                {
                    if (nm.IsServer)
                    {
                        var spawned = nm.SpawnManager.SpawnedObjectsList.ToList();
                        foreach (var obj in spawned)
                        {
                            try
                            {
                                if (obj != null && obj.IsSpawned)
                                {
                                    obj.Despawn(false);
                                }
                            }
                            catch (Exception ex) { Debug.LogWarning($"[{nameof(LobbyManager)}] Despawn of '{obj?.name}' failed during shutdown: {ex}"); }
                        }
                    }

                    nm.Shutdown();
                    Debug.Log("[LobbyManager] Network Manager Was Successfully Shutdowned");

                    // This Shutdown is voluntary, but NGO's OnClientDisconnectCallback can't tell, so the
                    // watchdog records a sticky HostLost that the next Game entry would read as a forced end.
                    // LobbyManager is the single voluntary-shutdown entry point (MainMenu and Game), so it
                    // consumes it here. Consumed twice, now and after the settle frames, because NGO does not
                    // document whether the callback fires synchronously or on a later transport tick.
                    _connectionWatchdog.Value.TryConsumePendingSessionEnd(out _);

                    const int FRAMES_AFTER_SHUTDOWN = 8;
                    for (int i = 0; i < FRAMES_AFTER_SHUTDOWN; i++)
                        await UniTask.Yield(PlayerLoopTiming.EarlyUpdate);

                    _connectionWatchdog.Value.TryConsumePendingSessionEnd(out _);
                }
            }
            catch (Exception exShutdown)
            {
                Debug.LogWarning($"ERROR SHUTTING DOWN NETWORK MANAGER!!!");
                RaiseError(exShutdown);
            }
            finally
            {
                ResetSessionSubsystems();
                Debug.Log("[LobbyManager] — [TryShutdownNetworkManagerAsync()] The states of the game components have been successfully reset.");
            }
        }


        private bool TryGetPlayerRegistry(out IPlayerRegistry playerRegistry)
    => _runtimeRegistry.Value.TryGetFirst(out playerRegistry);
    }
}
