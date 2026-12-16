using Avgurenok.API;
using Avgurenok.UI;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unity.Services.Lobbies.Models;
using UnityEngine;
using UnityEngine.SceneManagement;
using Avgurenok.Gameplay;

namespace Avgurenok.GameFlow
{
    /// <summary>
    /// Lobby use cases behind the main menu: quick dispatch, create, find, join, ready, kick, start, leave,
    /// plus the reactions to lobby events (kicked, crew closed, host lost) and the idle-host close.
    /// One operation at a time (RunExclusive); failures leave the lobby and show the error slip.
    /// Talks to the menu only through MainMenuUIHost.
    /// </summary>
    internal class LobbyFlowCoordinator : IDisposable, IInitializable
    {
        private const string NotEveryoneReady = "NOT EVERYONE IS READY YET.";
        private const string NotEveryoneConnected = "NOT EVERYONE HAS CONNECTED YET.\n\nWAIT A FEW SECONDS AND TRY AGAIN.";
        private const string HostLostInRoom = "THE CONNECTION TO THE CREW HOST WAS LOST.";
        private const string CrewClosedByHost = "THE CREW WAS CLOSED BY ITS HOST.";
        private const string RemovedFromCrew = "THE CREW HOST REMOVED YOU FROM THE CREW.";
        private const string RunEndedKicked = "YOUR RUN ENDED: THE CREW HOST REMOVED YOU FROM THE CREW.";
        private const string RunEndedClosed = "YOUR RUN ENDED: THE CREW HOST CLOSED THE CREW.";
        private const string RunEndedHostLost = "YOUR RUN ENDED: THE CONNECTION TO THE CREW HOST WAS LOST.\n\nTHE HOST MAY HAVE LEFT, OR ONE OF YOU LOST THE NETWORK.";
        private const string RunEndedOwnLinkLost = "YOUR RUN ENDED: THIS COMPUTER LOST ITS CONNECTION TO THE CREW SERVER.\n\nCHECK THE NETWORK.";
        private const string BackgroundTabHint = "A BROWSER TAB LEFT IN THE BACKGROUND CAN ALSO DROP THE LINK.";
        private const string CrewListingLost = "THE CREW LISTING WAS LOST DURING THE RUN: THE GAME FROZE OR THE NETWORK DROPPED FOR TOO LONG.\n\nOPEN A NEW CREW TO PLAY ON.";
        private const string QuickDispatchFailed = "NO CREW COULD BE REACHED AND NO RUN COULD BE STARTED.\n\nCHECK YOUR CONNECTION AND TRY AGAIN.";
        // Members can't tell an idle close from a dropped host by the network alone; the host announces it first.
        private static readonly TimeSpan IdleCloseNoticeDelay = TimeSpan.FromSeconds(4);

        private readonly ILobbyWriteService _lobbyWrite;
        private readonly ILobbyReadService _lobbyRead;
        private readonly ILobbyEventInterpreter _lobbyEventInterpreter;
        private readonly IPlayerLocalProfile _profile;
        private readonly IRuntimeRegistry _runtimeRegistry;
        private readonly IAuthenticator _authenticator;
        private readonly ILobbyListRefresher _lobbyListRefresher;
        private readonly IClientKickingService _clientKickingService;
        private readonly ILobbyStateService _lobbyStateService;
        private readonly INetworkSceneTransitioner _networkSceneTransitioner;
        private readonly IMenuSoundService _menuSounds;
        private readonly IConnectionWatchdogService _connectionWatchdog;
        private readonly DevLaunchSettingsSO _devLaunchSettings;
        private readonly LobbySystemGlobalSettingsSO _lobbySettings;
        private readonly IConnectionQualityService _connectionQuality;

        private readonly SemaphoreSlim _semaphore = new(1, 1);
        private CompositeDisposable _disposables = new();
        private CompositeDisposable _attachment;
        private MainMenuAutoStart _autoStart;
        private QuickDispatch _quickDispatch;
        private HostIdleWatch _idleWatch;
        private LobbyGhostSweeper _ghostSweeper;

        private MainMenuUIHost _ui;
        private MainMenuPanels Panels => _ui.Panels;

        public bool IsInitialized { get; private set; }

        public LobbyFlowCoordinator(
            ILobbyWriteService lobbyWrite,
            ILobbyReadService lobbyRead,
            ILobbyEventInterpreter lobbyEventInterpreter,
            IPlayerLocalProfile profile,
            IRuntimeRegistry runtimeRegistry,
            IAuthenticator authenticator,
            ILobbyListRefresher lobbyListRefresher,
            IClientKickingService clientKickingService,
            ILobbyStateService lobbyStateService,
            INetworkSceneTransitioner networkSceneTransitioner,
            IMenuSoundService menuSounds,
            IConnectionWatchdogService connectionWatchdog,
            IConnectionQualityService connectionQuality,
            DevLaunchSettingsSO devLaunchSettings,
            LobbySystemGlobalSettingsSO lobbySettings)
        {
            Guard.SafeFieldAssigning(ref _lobbyWrite, lobbyWrite);
            Guard.SafeFieldAssigning(ref _lobbyRead, lobbyRead);
            Guard.SafeFieldAssigning(ref _lobbyEventInterpreter, lobbyEventInterpreter);
            Guard.SafeFieldAssigning(ref _profile, profile);
            Guard.SafeFieldAssigning(ref _runtimeRegistry, runtimeRegistry);
            Guard.SafeFieldAssigning(ref _authenticator, authenticator);
            Guard.SafeFieldAssigning(ref _lobbyListRefresher, lobbyListRefresher);
            Guard.SafeFieldAssigning(ref _clientKickingService, clientKickingService);
            Guard.SafeFieldAssigning(ref _lobbyStateService, lobbyStateService);
            Guard.SafeFieldAssigning(ref _networkSceneTransitioner, networkSceneTransitioner);
            Guard.SafeFieldAssigning(ref _menuSounds, menuSounds);
            Guard.SafeFieldAssigning(ref _connectionWatchdog, connectionWatchdog);
            Guard.SafeFieldAssigning(ref _connectionQuality, connectionQuality);
            Guard.SafeFieldAssigning(ref _devLaunchSettings, devLaunchSettings);
            Guard.SafeFieldAssigning(ref _lobbySettings, lobbySettings);
        }

        public void Initialize()
        {
            if (IsInitialized) return;
            IsInitialized = true;

            _disposables.Add(_runtimeRegistry.Subscribe<MainMenuUIHost>(Attach, Detach));

            // Dev-only (DevLaunchSettingsSO): Game starts right after entering MainMenu, nobody browses the list.
            if (_devLaunchSettings.ImmediateStartGameplayScene)
                _lobbyListRefresher.StopRefreshing();
            _autoStart = new MainMenuAutoStart(this, _lobbyRead, _authenticator, _devLaunchSettings);
            _quickDispatch = new QuickDispatch(_lobbyWrite, _lobbyRead, _authenticator, _connectionQuality, _lobbySettings.HostIdleLimit);
            _ghostSweeper = new LobbyGhostSweeper(_lobbyRead, _authenticator, _clientKickingService);
            _idleWatch = new HostIdleWatch(_lobbyRead, _authenticator, IsGameSceneInPlay, _lobbySettings.HostIdleLimit, CloseIdleCrew);
        }

        public void Dispose()
        {
            _quickDispatch?.Cancel();
            _idleWatch?.Dispose();
            _ghostSweeper?.Dispose();
            _autoStart?.Dispose();
            DisposableExtensions.SafeDispose(ref _attachment, ref _disposables);
            _semaphore.Dispose();
        }

        // ─── Menu attachment ──────────────────────────────────────────────────

        private void Attach(MainMenuUIHost host)
        {
            Detach(host);
            _attachment = new CompositeDisposable();
            _ui = host;

            MainMenuPanels p = host.Panels;
            LobbyRoomUIAdviser room = host.LobbyRoomUIAdviser;
            LobbyListUIPanel list = p.LobbyListPanel;

            void QuickDispatch() => RunUseCase(QuickDispatchAsync());
            void CreateOpenLobby() => RunUseCase(CreateLobbyAndOpenRoomAsync(password: null));
            void FindLobby() => RunUseCase(OpenLobbyListAsync());

            _attachment.Add(host.Menu.AddCancelHandler(HandleMenuCancel));
            _attachment.AddSubscriptions(
                (() => p.Root.OnQuickDispatchClicked += QuickDispatch, () => p.Root.OnQuickDispatchClicked -= QuickDispatch),
                (() => p.Root.OnNewCrewClicked += CreateOpenLobby, () => p.Root.OnNewCrewClicked -= CreateOpenLobby),
                (() => p.Root.OnFindCrewClicked += FindLobby, () => p.Root.OnFindCrewClicked -= FindLobby),
                (() => p.HostPasswordEntryPanel.OnConfirmClicked += CreatePasswordLobby, () => p.HostPasswordEntryPanel.OnConfirmClicked -= CreatePasswordLobby),
                (() => p.JoinCodeEntryPanel.OnConfirmClicked += JoinByCode, () => p.JoinCodeEntryPanel.OnConfirmClicked -= JoinByCode),
                (() => p.ClientPasswordEntryPanel.OnConfirmClicked += JoinByPassword, () => p.ClientPasswordEntryPanel.OnConfirmClicked -= JoinByPassword),

                (() => list.OnRequestJoinById += JoinById, () => list.OnRequestJoinById -= JoinById),
                (() => list.OnRequestRefreshLobbyList += _lobbyListRefresher.RefreshOnceSafe, () => list.OnRequestRefreshLobbyList -= _lobbyListRefresher.RefreshOnceSafe),
                (() => list.OnPanelOpened += _lobbyListRefresher.StartSafeRefreshing, () => list.OnPanelOpened -= _lobbyListRefresher.StartSafeRefreshing),
                (() => list.OnPanelClosed += _lobbyListRefresher.StopRefreshing, () => list.OnPanelClosed -= _lobbyListRefresher.StopRefreshing),

                (() => room.OnRequestStartGame += AskToStart, () => room.OnRequestStartGame -= AskToStart),
                (() => room.OnRequestLeaveLobby += AskToLeave, () => room.OnRequestLeaveLobby -= AskToLeave),
                (() => room.OnRequestChangeReady += SetReady, () => room.OnRequestChangeReady -= SetReady),
                (() => room.OnRequestKickPlayer += KickPlayer, () => room.OnRequestKickPlayer -= KickPlayer),
                (() => _lobbyRead.OnLobbyJoined += room.SetupManually, () => _lobbyRead.OnLobbyJoined -= room.SetupManually),

                (() => _lobbyEventInterpreter.OnPlayerLeft += HandlePlayerLeft, () => _lobbyEventInterpreter.OnPlayerLeft -= HandlePlayerLeft),
                (() => _lobbyEventInterpreter.OnIWasKicked += HandleKicked, () => _lobbyEventInterpreter.OnIWasKicked -= HandleKicked),
                (() => _lobbyEventInterpreter.OnLobbyDestroyed += HandleCrewClosed, () => _lobbyEventInterpreter.OnLobbyDestroyed -= HandleCrewClosed),
                (() => _connectionWatchdog.OnForcedSessionEnd += HandleForcedSessionEndInLobby, () => _connectionWatchdog.OnForcedSessionEnd -= HandleForcedSessionEndInLobby));

            RestoreAfterLostRun();
        }

        /// <summary>
        /// MainMenu came back after a lost run (RunEndCoordinator) with the session still up: the crew lands on its
        /// form, the host reopens the lobby to newcomers, everyone is unready again, and the incident report lies on top.
        /// A solo offline host has no crew to return to, so its session is closed instead.
        /// </summary>
        private void RestoreAfterLostRun()
        {
            ServiceLocator.TryResolve(out IShiftReportService shift);
            ShiftReport report = null;
            bool hasReport = shift != null && shift.TryTake(out report);

            Lobby lobby = _lobbyRead.CurrentActualLobby;
            bool inCrew = _lobbyRead.SessionState == LobbySessionState.InLobby && lobby != null;

            // The Lobby dropped us mid-run while Netcode held (ConnectionWatchdogService): the form would point at a dead
            // listing nobody can join, so close the session and say why.
            string listingLost = null;
            if (_connectionWatchdog.TryTakeLobbyLostDuringRun(out var lostReason) && inCrew)
            {
                Debug.Log($"Flow: the crew listing was lost during the run ({lostReason}), closing the session");
                LeaveLobby();
                inCrew = false;
                listingLost = Loc.T(CrewListingLost);
            }

            if (inCrew)
            {
                bool isHost = NetcodeGuard.IsServer();
                Debug.Log($"Flow: back on the crew form after the run (host: {isHost})");
                _ui.OpenCrewForm(asHost: isHost);
                _ui.LobbyRoomUIAdviser.SetupManually(lobby);
                SetReady(false);
                if (isHost) _lobbyWrite.ReopenLobbyAfterRunAsync().Forget();
            }
            else if (hasReport && _lobbyRead.SessionState == LobbySessionState.InLobby)
            {
                Debug.Log("Flow: solo run lost, closing the offline session");
                LeaveLobby();
            }

            if (hasReport) _ui.ShowShiftReport(report);
            if (listingLost != null) _ui.ShowMessage(listingLost);
            if (_connectionWatchdog.TryTakeMenuNotice(out var endReason, out bool wasHost))
                _ui.ShowMessage(ForcedRunEndNotice(endReason, wasHost));
        }

        private static string ForcedRunEndNotice(SessionEndReason reason, bool wasHost)
        {
            string text = reason switch
            {
                SessionEndReason.Kicked => Loc.T(RunEndedKicked),
                SessionEndReason.LobbyClosed => Loc.T(RunEndedClosed),
                _ when wasHost => Loc.T(RunEndedOwnLinkLost),
                _ => Loc.T(RunEndedHostLost),
            };
            if (reason == SessionEndReason.HostLost && Application.platform == RuntimePlatform.WebGLPlayer)
                text += "\n\n" + Loc.T(BackgroundTabHint);
            return text;
        }

        private void Detach(MainMenuUIHost host)
        {
            DisposableExtensions.SafeDispose(ref _attachment);
            // A host from an unloaded MainMenu must not be used until the next one attaches.
            if (host == _ui) _ui = null;
        }

        /// <summary>True once the current MainMenu's UI host is attached (it registers a little after the scene activates).</summary>
        internal bool IsMenuAttached => _ui != null;

        /// <summary>The lobby-only part of Esc; the rest (slips, back, settings) is PaperMenu's.</summary>
        private bool HandleMenuCancel()
        {
            UIPanelsOperator stack = _ui.Menu.Stack;

            // Esc during quick dispatch abandons it; once the run is loading there is nothing left to cancel.
            if (_quickDispatch.IsRunning)
            {
                _quickDispatch.Cancel();
                return true;
            }
            if (_networkSceneTransitioner.IsTransitioning) return true;

            bool inLobbySheets = stack.Contains(Panels.LobbyRoom) || stack.Contains(Panels.LobbyListPanel);

            // Esc on the wait slip cancels the in-flight create/join connect.
            if (inLobbySheets && _lobbyRead.SessionState == LobbySessionState.Connecting)
            {
                LeaveLobby();
                return true;
            }

            // On the crew form Esc asks before leaving, like the LEAVE line does.
            if (stack.Top == Panels.LobbyRoom && Panels.LobbyRoom.IsShown)
            {
                AskToLeave();
                return true;
            }

            // A list refresh can't be cancelled: drop the wait slip and the sheet under it.
            if (stack.Top == Panels.LobbyLoadingPanel)
            {
                _ui.CloseWaiting();
                stack.Back();
                return true;
            }

            return false;
        }

        // ─── Use cases ────────────────────────────────────────────────────────

        private void CreatePasswordLobby(string password, string _)
        {
            _ui.Menu.Close(Panels.HostPasswordEntryPanel);
            RunUseCase(CreateLobbyAndOpenRoomAsync(password));
        }

        private void JoinById(string lobbyId) => RunUseCase(JoinLobbyAsync(lobbyId, isCode: false, password: null));

        private void JoinByCode(string code, string _)
        {
            _ui.Menu.Close(Panels.JoinCodeEntryPanel);
            RunUseCase(JoinLobbyAsync(code, isCode: true, password: null));
        }

        private void JoinByPassword(string password, string lobbyId)
        {
            _ui.Menu.Close(Panels.ClientPasswordEntryPanel);
            RunUseCase(JoinLobbyAsync(lobbyId, isCode: false, password));
        }

        /// <summary>Opens the crew form under the wait slip, creates the lobby, reveals the form. No password = open crew.</summary>
        internal UniTask CreateLobbyAndOpenRoomAsync(string password) => RunExclusive(async () =>
        {
            Debug.Log("Flow: Create Lobby requested");
            _ui.ShowWaiting(Panels.LobbyRoom);

            if (string.IsNullOrWhiteSpace(password))
                await _lobbyWrite.CreateOpenLobbyAsync(GenerateLobbyName(), _profile.Nickname);
            else
                await _lobbyWrite.CreatePasswordLobbyAsync(GenerateLobbyName(), _profile.Nickname, password);

            _ui.EndWaiting(Panels.LobbyRoom);
            Panels.LobbyRoom.SetHostControls(true);
        });

        private UniTask JoinLobbyAsync(string lobbyIdOrCode, bool isCode, string password) => RunExclusive(async () =>
        {
            bool hasPassword = !string.IsNullOrWhiteSpace(password);
            Debug.Log(isCode ? $"Flow: Join Lobby by code {lobbyIdOrCode} requested"
                : hasPassword ? $"Flow: Join Password Lobby {lobbyIdOrCode} requested"
                : $"Flow: Join Lobby {lobbyIdOrCode} requested");
            _ui.ShowWaiting(Panels.LobbyRoom);

            if (isCode)
                await _lobbyWrite.JoinLobbyByCodeAsync(lobbyIdOrCode, _profile.Nickname);
            else if (hasPassword)
                await _lobbyWrite.JoinPasswordLobbyByIdAsync(lobbyIdOrCode, _profile.Nickname, password);
            else
                await _lobbyWrite.JoinLobbyByIdAsync(lobbyIdOrCode, _profile.Nickname);

            _ui.EndWaiting(Panels.LobbyRoom);
            Panels.LobbyRoom.SetHostControls(false);
        });

        /// <summary>
        /// QUICK RUN (Quick Dispatch): join the fullest open crew, else open one and start the run at once, else a solo run.
        /// The wait slip stays up through all of it and says which step is running.
        /// </summary>
        private UniTask QuickDispatchAsync() => RunExclusive(async () =>
        {
            Debug.Log("Flow: Quick Dispatch requested");
            _ui.ShowStatusWaiting(Loc.T("LOOKING FOR AN OPEN CREW"));
            QuickDispatch.Outcome outcome = await _quickDispatch.RunAsync(_profile.Nickname, GenerateLobbyName(), _ui.SetWaitStatus);
            Debug.Log($"Flow: Quick Dispatch finished: {outcome}");

            switch (outcome)
            {
                case QuickDispatch.Outcome.JoinedCrew:
                    _ui.OpenCrewForm(asHost: false);
                    break;
                case QuickDispatch.Outcome.HostingCrew:
                    await MarkReadyQuietlyAsync();
                    BeginRun();
                    break;
                case QuickDispatch.Outcome.HostingSolo:
                    _networkSceneTransitioner.Server_StartGameTransition();
                    break;
                case QuickDispatch.Outcome.Failed:
                    _ui.CloseWaiting();
                    _ui.ShowError(Loc.T(QuickDispatchFailed));
                    break;
                default:
                    _ui.CloseWaiting();
                    break;
            }
        });

        private UniTask OpenLobbyListAsync() => RunExclusive(async () =>
        {
            Debug.Log("Flow: Search Lobbies requested");
            _ui.ShowWaiting(Panels.LobbyListPanel);
            await _lobbyListRefresher.TryRefreshOnceSafeAsync();
            _ui.EndWaiting(Panels.LobbyListPanel);
        });

        internal UniTask StartOfflineGameAsync(string nickname) => RunExclusive(async () =>
        {
            Debug.Log("Flow: OFFLINE start requested (no Auth / Relay / Lobby)");
            await _lobbyWrite.StartOfflineHostAsync(nickname);
            _networkSceneTransitioner.Server_StartGameTransition();
        });

        /// <summary>Dev (MPPM loopback crew): offline host, waitForCrew lets the clones connect over 127.0.0.1, then the run.</summary>
        internal UniTask StartLoopbackCrewAsync(string nickname, Func<UniTask> waitForCrew) => RunExclusive(async () =>
        {
            Debug.Log("Flow: LOOPBACK crew start requested (offline host, MPPM clones join 127.0.0.1)");
            await _lobbyWrite.StartOfflineHostAsync(nickname);
            await waitForCrew();
            _networkSceneTransitioner.Server_StartGameTransition();
        });

        /// <summary>Dev (MPPM clone): joins the main editor's loopback crew; its scene transition brings the run.</summary>
        internal UniTask JoinLoopbackCrewAsync(string playerId) => RunExclusive(async () =>
        {
            Debug.Log($"Flow: LOOPBACK join requested as {playerId}");
            await _lobbyWrite.JoinLoopbackHostAsync(playerId);
        });

        /// <summary>Dev start: the host is alone, so skip the ready/connected checks (the cached lobby may lag the ready flag).</summary>
        internal async UniTask StartAloneAsHostAsync()
        {
            await MarkReadyQuietlyAsync();
            await RunExclusive(() =>
            {
                BeginRun();
                return Task.CompletedTask;
            });
        }

        private async UniTask MarkReadyQuietlyAsync()
        {
            try
            {
                await _lobbyWrite.UpdateReadinessThreadSafeAsync(_ => true);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"Flow: start alone — ready flag not sent: {ex.Message}");
            }
        }

        /// <summary>Host only. Locks the lobby (no newcomers mid-run, gone from the list) and loads Game.</summary>
        private void BeginRun()
        {
            if (!NetcodeGuard.IsServer()) return;
            _lobbyWrite.LockLobbyForRunAsync().Forget();
            _networkSceneTransitioner.Server_StartGameTransition();
        }

        private void AskToStart()
        {
            string crew = _lobbyRead.CurrentActualLobby?.Name ?? string.Empty;
            _ui.Ask(Loc.F("START THE RUN FOR CREW {0}?\n\nEVERYONE ON THIS FORM BOARDS THE CARRIER NOW.", crew),
                () => RunUseCase(StartGameAsync()));
        }

        private void AskToLeave()
        {
            Lobby lobby = _lobbyRead.CurrentActualLobby;
            if (lobby == null)
            {
                LeaveLobby();
                return;
            }

            string message = lobby.HostId == _authenticator.PlayerId
                ? Loc.F("CLOSE CREW {0}?\n\nEVERYONE IN IT GOES BACK TO THE MAIN MENU.", lobby.Name)
                : Loc.T("LEAVE THIS CREW?\n\nYOU CAN JOIN IT AGAIN LATER IF THERE IS ROOM.");
            _ui.Ask(message, LeaveLobby);
        }

        private UniTask StartGameAsync() => RunExclusive(() =>
        {
            var nm = Unity.Netcode.NetworkManager.Singleton;
            Lobby lobby = _lobbyEventInterpreter.CurrentActualLobby;
            Debug.Log($"Flow: Start Game requested (server: {NetcodeGuard.IsServer()}, listening: {nm != null && nm.IsListening}, " +
                      $"lobby players: {lobby?.Players?.Count}, ngo clients: {(nm != null ? nm.ConnectedClientsIds.Count : 0)})");

            if (!NetcodeGuard.IsServer()) return Task.CompletedTask;

            if (_devLaunchSettings.ImmediateStartGameplayScene)
            {
                BeginRun();
                return Task.CompletedTask;
            }

            // Uses the cached lobby rather than waiting for a fresh update.
            if (lobby == null) return Task.CompletedTask;

            if (!_lobbyStateService.AreAllPlayersReady(lobby))
            {
                Debug.Log("Flow: start canceled, not all players are ready.");
                _ui.ShowMessage(Loc.T(NotEveryoneReady));
                return Task.CompletedTask;
            }

            // Ready in Lobby != connected over NGO: a client may still be retrying Relay, and the
            // scene would reach it only via late sync, after players have already spawned.
            int connected = nm != null ? nm.ConnectedClientsIds.Count : 0;
            if (connected < lobby.Players.Count)
            {
                Debug.Log($"Flow: start canceled, only {connected}/{lobby.Players.Count} lobby players are connected over NGO.");
                _ui.ShowMessage(Loc.T(NotEveryoneConnected));
                return Task.CompletedTask;
            }

            BeginRun();
            return Task.CompletedTask;
        });

        // Deliberately not run under the semaphore: the ready toggle must not wait behind a long operation.
        private void SetReady(bool isReady) => SetReadyAsync(isReady).Forget();

        private async UniTaskVoid SetReadyAsync(bool isReady)
        {
            Debug.Log($"Flow: Toggle ready for {_authenticator.PlayerId}");
            try
            {
                await _lobbyWrite.UpdateReadinessThreadSafeAsync(_ => isReady);
            }
            catch (OperationCanceledException)
            {
                // Left the lobby while the readiness update waited on cooldown.
            }
            catch (Exception ex)
            {
                FailAndLeave(ex);
            }
        }

        private void KickPlayer(string playerId) => RunUseCase(RunExclusive(async () =>
        {
            Debug.Log($"Flow: Kick player {playerId}");
            await _clientKickingService.Server_KickPlayerAsync(playerId);
        }));

        /// <summary>Closes the crew form at once, then leaves in the background. Not exclusive: it must cancel a connect.</summary>
        private void LeaveLobby() => LeaveLobbyAsync().Forget();

        private async UniTaskVoid LeaveLobbyAsync()
        {
            Debug.Log("Flow: Leave Lobby");
            _ui.CloseCrewForm();

            // Session state, not CurrentActualLobby: while Connecting there is no lobby yet but leave must cancel.
            if (_lobbyRead.SessionState == LobbySessionState.Idle) return;
            _quickDispatch.RememberLeft(_lobbyEventInterpreter.CurrentActualLobby, _authenticator.PlayerId);

            _menuSounds.Play(MenuSoundEvent.Error);
            try
            {
                await _lobbyWrite.LeaveLobbyAndShutdownNetworkManagerAsync(_lobbyEventInterpreter.CurrentActualLobby);
            }
            catch (Exception ex)
            {
                _ui.ShowError(Loc.T(ex.Message));
                Debug.LogException(ex);
            }
            finally
            {
                // Our own Shutdown echoes as HostLost; left pending, it would end the NEXT run on its first frame.
                _connectionWatchdog.TryConsumePendingSessionEnd(out _);
            }
        }

        // ─── Lobby events ─────────────────────────────────────────────────────

        private void HandlePlayerLeft(Lobby _, string playerId)
        {
            if (string.IsNullOrEmpty(playerId) || playerId != _authenticator.PlayerId) return;
            // Waits for a running operation, so a join that is still finishing doesn't reopen the form.
            RunUseCase(RunExclusive(() =>
            {
                Debug.Log($"Flow: Handling Player Left: {playerId}");
                LeaveLobby();
                return Task.CompletedTask;
            }));
        }

        // Once Game is loading, PauseMenuFlowCoordinator handles forced ends via ConnectionWatchdogService.
        private void HandleKicked(Lobby lastKnown)
        {
            if (IsGameSceneInPlay()) return;
            Debug.Log("Flow: Handling I was kicked");
            LeaveLobby();
            _quickDispatch.RememberKicked(lastKnown);
            _ui?.ShowMessage(Loc.T(RemovedFromCrew));
        }

        private void HandleCrewClosed(Lobby lastKnown)
        {
            if (IsGameSceneInPlay()) return;
            Debug.Log("Flow: Handling lobby closed");
            LeaveLobby();
            _ui?.ShowMessage(LobbyFacts.WasClosedForIdle(lastKnown, _lobbySettings.HostIdleLimit) ? CrewClosedForIdle() : Loc.T(CrewClosedByHost));
        }

        /// <summary>
        /// HostIdleWatch: the host kept the crew form open too long. Announce why, give members a moment to
        /// read it from the lobby data, then close the crew like the CLOSE line would.
        /// </summary>
        private void CloseIdleCrew() => RunUseCase(RunExclusive(async () =>
        {
            Debug.Log("Flow: the host left the crew form idle too long, closing the crew");
            await _lobbyWrite.AnnounceLobbyCloseAsync(Keys.CloseReasonIdle);
            await UniTask.Delay(IdleCloseNoticeDelay, DelayType.Realtime);
            if (_lobbyRead.SessionState != LobbySessionState.InLobby || IsGameSceneInPlay()) return;

            LeaveLobby();
            _ui?.ShowMessage(Loc.F("YOUR CREW WAS CLOSED.\n\nTHE RUN WAS NOT STARTED FOR {0} MINUTES. OPEN A NEW CREW WHEN EVERYONE IS READY.", IdleMinutes()));
        }));

        private string CrewClosedForIdle() =>
            Loc.F("THE CREW WAS CLOSED.\n\nITS HOST DID NOT START THE RUN FOR {0} MINUTES.", IdleMinutes());

        private int IdleMinutes() => (int)Math.Round(_lobbySettings.HostIdleLimit.TotalMinutes);

        /// <summary>
        /// The host vanished while we are in the crew form (before the game starts). Without this the client
        /// stays in a room with dead NGO and a stale HostLost fires on the next Game entry.
        /// Kicked/LobbyClosed come through the interpreter events instead.
        /// </summary>
        private void HandleForcedSessionEndInLobby(SessionEndReason reason)
        {
            // Kicked: the host's kick drops Netcode first with KickReasons.ByHost; the Lobby event may never come.
            if (reason != SessionEndReason.HostLost && reason != SessionEndReason.Kicked) return;
            // Ignore echoes of our own leave (Leaving) and Shutdown between connect retries (Connecting).
            if (_lobbyRead.SessionState != LobbySessionState.InLobby) return;
            if (IsGameSceneInPlay()) return;

            Debug.Log("Flow: host lost while in the lobby room");
            // An idle-closing host drops NGO before it deletes the lobby, so the reason arrives here.
            Lobby lastKnown = _lobbyEventInterpreter.CurrentActualLobby;
            _connectionWatchdog.TryConsumePendingSessionEnd(out _);
            LeaveLobby();
            if (reason == SessionEndReason.Kicked)
            {
                _quickDispatch.RememberKicked(lastKnown);
                _ui.ShowMessage(Loc.T(RemovedFromCrew));
                return;
            }
            _ui.ShowMessage(LobbyFacts.WasClosedForIdle(lastKnown, _lobbySettings.HostIdleLimit) ? CrewClosedForIdle() : Loc.T(HostLostInRoom));
        }

        // ─── Helpers ──────────────────────────────────────────────────────────

        private bool IsGameSceneInPlay()
            => _networkSceneTransitioner.IsTransitioning || SceneManager.GetSceneByName(ScenesKeys.Game).IsValid();

        private static void RunUseCase(UniTask useCase) => useCase.Forget();

        private async UniTask RunExclusive(Func<Task> action)
        {
            await _semaphore.WaitAsync();
            try
            {
                await UniTask.SwitchToMainThread();
                await action();
            }
            catch (OperationCanceledException)
            {
                // Cancelled by Back/Leave during connect; LobbyManager already rolled back.
                Debug.Log("Flow: operation cancelled");
                if (_ui != null) _ui.CloseWaiting();
            }
            catch (Exception ex)
            {
                FailAndLeave(ex);
            }
            finally
            {
                _semaphore.Release();
            }
        }

        private void FailAndLeave(Exception ex)
        {
            Debug.LogException(ex);
            if (_ui == null) return;
            try
            {
                LeaveLobby();
            }
            catch (Exception leaveEx)
            {
                Debug.LogException(leaveEx);
                _ui.Menu.Stack.ReturnToRoot();
            }
            _ui.ShowError(Loc.T(ex.Message));
        }

        // ─── Dev (NetCheats: MPPM / two-machine tests) ──────────────────────────

        /// <summary>Dev: opens an open crew from the main menu, as the OPEN A CREW button does.</summary>
        internal UniTask DevHostOpenCrewAsync() => _ui == null
            ? throw new InvalidOperationException("Not in the main menu.")
            : CreateLobbyAndOpenRoomAsync(null);

        /// <summary>Dev: joins the first open crew (the given code when not empty), as the crew list does.</summary>
        internal async UniTask<string> DevJoinCrewAsync(string code)
        {
            if (_ui == null) return "not in the main menu";
            if (!string.IsNullOrWhiteSpace(code))
            {
                await JoinLobbyAsync(code.Trim(), isCode: true, password: null);
                return $"join by code {code} sent";
            }

            await _authenticator.InitializeServicesAsync();
            List<Lobby> crews = await _lobbyWrite.QueryJoinableLobbiesAsync(TimeSpan.FromSeconds(8), CancellationToken.None);
            Lobby crew = crews?.Find(l => l.HostId != _authenticator.PlayerId);
            if (crew == null) return $"no open crew to join ({crews?.Count ?? 0} listed)";
            await JoinLobbyAsync(crew.Id, isCode: false, password: null);
            return $"joined crew {crew.Name} ({crew.Players.Count} aboard)";
        }

        /// <summary>Dev: the FIND A CREW button (wait slip, one list refresh, then the list sheet).</summary>
        internal UniTask DevOpenLobbyListAsync() => _ui == null
            ? throw new InvalidOperationException("Not in the main menu.")
            : OpenLobbyListAsync();

        /// <summary>Dev: one line about the current crew.</summary>
        internal string DevLobbySummary()
        {
            Lobby lobby = _lobbyRead.CurrentActualLobby;
            return lobby == null ? "none" : $"{lobby.Name} code={lobby.LobbyCode} players={lobby.Players.Count}";
        }

        /// <summary>Dev: the READY toggle.</summary>
        internal void DevSetReady(bool ready) => SetReady(ready);

        /// <summary>Dev: the host's START button (same checks: everyone ready and connected), without the confirm dialog.</summary>
        internal UniTask DevStartRunAsync() => StartGameAsync();

        internal static string GenerateLobbyName() =>
            $"{(char)('A' + UnityEngine.Random.Range(0, 26))}-{UnityEngine.Random.Range(0, 100):000}";
    }
}
