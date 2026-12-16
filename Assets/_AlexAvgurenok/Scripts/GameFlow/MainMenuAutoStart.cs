using Avgurenok.API;
using Cysharp.Threading.Tasks;
using Unity.Netcode;
using System;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Avgurenok.GameFlow
{
    /// <summary>
    /// Starts a game straight from MainMenu without a player: the dev Immediate Start setting
    /// (DevLaunchSettingsSO) and the menu-restart cheat. Owned by LobbyFlowCoordinator, whose use cases it reuses.
    /// </summary>
    internal sealed class MainMenuAutoStart : IDisposable
    {
        private static readonly TimeSpan SignInTimeout = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan SignInRetryDelay = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan MenuAttachTimeout = TimeSpan.FromSeconds(10);

        private readonly LobbyFlowCoordinator _lobbyFlow;
        private readonly ILobbyReadService _lobbyRead;
        private readonly IAuthenticator _authenticator;
        private readonly DevLaunchSettingsSO _devLaunchSettings;
        private readonly Lazy<IGameRestartService> _restart = new(() => ServiceLocator.Resolve<IGameRestartService>());

        // Aborts the sign-in wait if the app closes first.
        private readonly CancellationTokenSource _lifetimeCts = new();

        // The first MainMenu entry after launch already started a game; later ones only on Infinite Restart.
        private bool _immediateStartDone;

        public MainMenuAutoStart(LobbyFlowCoordinator lobbyFlow, ILobbyReadService lobbyRead,
            IAuthenticator authenticator, DevLaunchSettingsSO devLaunchSettings)
        {
            _lobbyFlow = lobbyFlow;
            _lobbyRead = lobbyRead;
            _authenticator = authenticator;
            _devLaunchSettings = devLaunchSettings;

            // Always listened to: the menu-restart cheat starts a game from MainMenu even without Immediate Start.
            SceneManager.activeSceneChanged += HandleActiveSceneChanged;
            _restart.Value.OnMenuRestartRequested += HandleMenuRestartRequested;
        }

        public void Dispose()
        {
            CTSExtensions.SafeCancel(_lifetimeCts);
            SceneManager.activeSceneChanged -= HandleActiveSceneChanged;
            if (ServiceLocator.TryResolve(out IGameRestartService restart))
                restart.OnMenuRestartRequested -= HandleMenuRestartRequested;
        }

        private void HandleActiveSceneChanged(Scene _, Scene next)
        {
            if (next.name == ScenesKeys.MainMenu) TryStartAsync().Forget();
        }

        // Requested while already in MainMenu (in Game, PauseMenuFlowCoordinator leaves first and the scene change starts it).
        private void HandleMenuRestartRequested(MenuRestartRequest _)
        {
            if (SceneManager.GetActiveScene().name == ScenesKeys.MainMenu) TryStartAsync().Forget();
        }

        private async UniTaskVoid TryStartAsync()
        {
            if (_restart.Value.TryConsumeMenuRestart(out MenuRestartRequest cheat))
            {
                if (_lobbyRead.SessionState != LobbySessionState.Idle)
                {
                    Debug.LogWarning("Flow: menu restart refused — already in a lobby session; leave it first.");
                    return;
                }
                _immediateStartDone = true;
                await StartAsync(cheat.Mode == MenuRestartMode.Offline);
                return;
            }

            if (!_devLaunchSettings.ImmediateStartGameplayScene) return;

            // First entry always starts. Returning to MainMenu restarts only if the game ENDED with
            // Infinite Restart on; a manual leave from pause does not continue the loop.
            if (_immediateStartDone && !(_devLaunchSettings.InfiniteRestart && _restart.Value.ConsumeMenuAutoStart()))
                return;
            _immediateStartDone = true;
            await StartAsync(_devLaunchSettings.OfflineNetcode);
        }

        /// <summary>
        /// Offline host, or a fresh public lobby started by the host (alone, or with the MPPM clones once they connect).
        /// An MPPM clone joins the main editor's crew instead (MppmDevCrew).
        /// </summary>
        private async UniTask StartAsync(bool offline)
        {
            bool clone = MppmDevCrew.IsClone;
            DateTime startedUtc = DateTime.UtcNow;
            if (offline)
            {
                // Loopback crew: no Relay, so the link is clean (netcode measurements; latency only via NetLag).
                if (clone)
                {
                    MppmDevCrew.Announce();
                    await JoinHostCrewAsync(startedUtc);
                    return;
                }
                MppmDevCrew.ClearCode();
                if (MppmDevCrew.LiveCloneCount() == 0)
                {
                    await _lobbyFlow.StartOfflineGameAsync(_devLaunchSettings.OfflineNickname);
                    return;
                }
                await _lobbyFlow.StartLoopbackCrewAsync(_devLaunchSettings.OfflineNickname, WaitForLoopbackClonesAsync);
                return;
            }

            if (clone) MppmDevCrew.Announce();
            else MppmDevCrew.ClearCode();

            // MainMenu activates before anonymous sign-in finishes (~1 s on web); a lobby can't be created until then.
            if (!await WaitForSignInAsync()) return;
            if (!await WaitForMenuAsync()) return;

            if (clone)
            {
                await JoinHostCrewAsync(startedUtc);
                return;
            }

            await _lobbyFlow.CreateLobbyAndOpenRoomAsync(password: null);
            if (_lobbyRead.SessionState != LobbySessionState.InLobby) return; // creation failed and showed its error

            await WaitForClonesAsync();
            if (_lifetimeCts.IsCancellationRequested) return;
            await _lobbyFlow.StartAloneAsHostAsync();
        }

        // ─── MPPM (editor) ──────────────────────────────────────────────────────

        private static readonly TimeSpan CloneCodeTimeout = TimeSpan.FromSeconds(40);
        private static readonly TimeSpan CloneAnnounceGrace = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan CloneConnectTimeout = TimeSpan.FromSeconds(30);
        // A previous session's code is older than this before our own start.
        private static readonly TimeSpan CodeNotBeforeSlack = TimeSpan.FromSeconds(15);

        /// <summary>Clone: polls the host's crew code and joins it.</summary>
        private async UniTask JoinHostCrewAsync(DateTime startedUtc)
        {
            DateTime notBefore = startedUtc - CodeNotBeforeSlack;
            DateTime deadline = DateTime.UtcNow + CloneCodeTimeout;
            string code;
            while (!MppmDevCrew.TryReadCode(notBefore, out code))
            {
                if (DateTime.UtcNow > deadline)
                {
                    Debug.LogWarning($"Flow: MPPM clone — no crew code from the main editor within {CloneCodeTimeout.TotalSeconds:F0} s; staying in the menu.");
                    return;
                }
                if (await UniTask.Delay(500, cancellationToken: _lifetimeCts.Token).SuppressCancellationThrow()) return;
            }

            if (MppmDevCrew.TryParseLoopbackCode(code, out ulong seed))
            {
                ServiceLocator.Resolve<IWorldSeedService>().SetSeed(seed);
                Debug.Log($"Flow: MPPM clone joins the main editor's LOOPBACK crew as {MppmDevCrew.OwnPlayerId()}, seed {SeedGenerator.Format(seed)}.");
                await _lobbyFlow.JoinLoopbackCrewAsync(MppmDevCrew.OwnPlayerId());
                return;
            }

            Debug.Log($"Flow: MPPM clone joins the main editor's crew {code}.");
            string result = await _lobbyFlow.DevJoinCrewAsync(code);
            Debug.Log($"Flow: MPPM clone — {result}.");
        }

        /// <summary>
        /// Host: publishes the code, then waits until every announced clone is connected (or the timeout) before the run
        /// starts, so nobody joins mid-run. Without clones it returns after the short announce grace.
        /// </summary>
        private async UniTask WaitForClonesAsync()
        {
            string code = _lobbyRead.CurrentActualLobby?.LobbyCode;
            if (string.IsNullOrEmpty(code)) return;
            MppmDevCrew.PublishCode(code);

            DateTime graceEnd = DateTime.UtcNow + CloneAnnounceGrace;
            DateTime deadline = DateTime.UtcNow + CloneConnectTimeout;
            int expected = 0;
            while (true)
            {
                expected = Mathf.Max(expected, MppmDevCrew.FreshCloneCount());
                int connected = NetworkManager.Singleton != null ? NetworkManager.Singleton.ConnectedClientsIds.Count - 1 : 0;
                if (expected == 0 && DateTime.UtcNow > graceEnd) return;
                if (expected > 0 && connected >= expected)
                {
                    Debug.Log($"Flow: MPPM — {connected} clone(s) connected, starting the run.");
                    return;
                }
                if (DateTime.UtcNow > deadline)
                {
                    Debug.LogWarning($"Flow: MPPM — {connected}/{expected} clone(s) connected after {CloneConnectTimeout.TotalSeconds:F0} s; starting anyway.");
                    return;
                }
                if (await UniTask.Delay(250, cancellationToken: _lifetimeCts.Token).SuppressCancellationThrow()) return;
            }
        }

        // Clones boot in the background and announce late: wait this long for every live clone editor to announce.
        private static readonly TimeSpan LoopbackAnnounceGrace = TimeSpan.FromSeconds(10);

        /// <summary>
        /// Loopback crew host (NGO already listening on 127.0.0.1): publishes the loopback marker, pre-registers every
        /// announced clone's PlayerInfo (no lobby bridge offline), and waits until they are connected before the run.
        /// </summary>
        private async UniTask WaitForLoopbackClonesAsync()
        {
            MppmDevCrew.PublishCode(MppmDevCrew.LoopbackCode(ServiceLocator.Resolve<IWorldSeedService>().Seed));
            int recent = MppmDevCrew.LiveCloneCount();
            DateTime graceEnd = DateTime.UtcNow + LoopbackAnnounceGrace;
            DateTime deadline = DateTime.UtcNow + CloneConnectTimeout;
            var ids = new System.Collections.Generic.List<string>();
            var registered = new System.Collections.Generic.HashSet<string>();
            while (true)
            {
                MppmDevCrew.FreshClonePlayerIds(ids);
                foreach (string id in ids)
                    if (!registered.Contains(id) && TryPreRegisterClone(id, registered.Count + 1)) registered.Add(id);

                int connected = NetworkManager.Singleton != null ? NetworkManager.Singleton.ConnectedClientsIds.Count - 1 : 0;
                bool allAnnounced = ids.Count >= recent || DateTime.UtcNow > graceEnd;
                if (allAnnounced && connected >= ids.Count)
                {
                    Debug.Log($"Flow: MPPM loopback — {connected} clone(s) connected, starting the run.");
                    return;
                }
                if (DateTime.UtcNow > deadline)
                {
                    Debug.LogWarning($"Flow: MPPM loopback — {connected}/{ids.Count} clone(s) connected after {CloneConnectTimeout.TotalSeconds:F0} s; starting anyway.");
                    return;
                }
                if (await UniTask.Delay(250, cancellationToken: _lifetimeCts.Token).SuppressCancellationThrow()) return;
            }
        }

        // The lobby bridge writes a Relay joiner's PlayerInfo; offline the host does it from the clone's announce file.
        private static bool TryPreRegisterClone(string playerId, int crewIndex)
        {
            if (!ServiceLocator.Resolve<IRuntimeRegistry>().TryGetFirst(out IPlayerRegistry registry) || !registry.IsActive)
                return false;
            registry.Server_UpdateLobbyData(new PlayerInfo
            {
                LobbyPlayerId = playerId,
                Nickname = PlayerInfo.ToFixedNickname($"Clone {crewIndex}"),
                ColorIndex = (byte)crewIndex,
                IsReady = true,
            });
            return true;
        }

        /// <summary>
        /// The lobby use cases drive the menu panels, but MainMenuUIHost registers a little after the scene activates;
        /// with a cached sign-in the lobby used to be created before it (NullReferenceException in CreateLobbyAndOpenRoomAsync).
        /// </summary>
        private async UniTask<bool> WaitForMenuAsync()
        {
            using var cts = CTSExtensions.CreateTimeoutCts(MenuAttachTimeout, _lifetimeCts.Token);
            try
            {
                await UniTask.WaitUntil(() => _lobbyFlow.IsMenuAttached, cancellationToken: cts.Token);
                return true;
            }
            catch (OperationCanceledException)
            {
                if (!_lifetimeCts.IsCancellationRequested)
                    Debug.LogError($"Flow: immediate start aborted — the main menu UI did not attach within {MenuAttachTimeout.TotalSeconds:F0} s.");
                return false;
            }
        }

        /// <summary>Retries sign-in with a pause until SignInTimeout: the network is often still waking up.</summary>
        private async UniTask<bool> WaitForSignInAsync()
        {
            using var cts = CTSExtensions.CreateTimeoutCts(SignInTimeout, _lifetimeCts.Token);
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    await _authenticator.EnsureServicesInitializedAsync(cts.Token);
                    if (attempt > 1) Debug.Log($"Flow: immediate start — signed in on attempt {attempt}.");
                    return true;
                }
                catch (OperationCanceledException)
                {
                    return SignInAborted();
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"Flow: immediate start — sign-in attempt {attempt} failed, retrying: {ex.Message}");
                }

                if (await UniTask.Delay(SignInRetryDelay, DelayType.Realtime, PlayerLoopTiming.Update, cts.Token)
                        .SuppressCancellationThrow())
                    return SignInAborted();
            }
        }

        private bool SignInAborted()
        {
            if (!_lifetimeCts.IsCancellationRequested)
                Debug.LogWarning($"Flow: immediate start aborted — not signed in within {SignInTimeout.TotalSeconds:0} s.");
            return false;
        }
    }
}
