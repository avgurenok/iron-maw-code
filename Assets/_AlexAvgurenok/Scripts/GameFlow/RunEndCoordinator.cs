using Avgurenok.API;
using Avgurenok.Gameplay;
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
    /// The end of a lost run. Defeat is a crew matter only: the host ends the run once no living contributor is left
    /// (all died between Repositories, or the Persecutor devoured the Carrier and pulled in the rest). Then:
    ///   [host]  short pause for the death views -> GameRestartRelay.EndRun(cause) to everyone
    ///   [all]   cover the screen (return screen), build this contributor's shift report, close the stats run
    ///   [host]  despawn the run's objects -> NGO unloads Game everywhere (session and lobby stay up)
    ///   [all]   once Game is gone: load MainMenu locally; LobbyFlowCoordinator reopens the crew form with the report
    /// A dropped host during the return falls back to a full leave. The dev flag RestartInPlaceOnGameEnd keeps the old
    /// in-place restart instead (GameRestartCoordinator).
    /// </summary>
    internal sealed class RunEndCoordinator : IInitializable, IDisposable
    {
        private const float DeathViewSeconds = 3f;
        private const float ReportSeconds = 2.5f;
        private const float UnloadTimeoutSeconds = 30f;
        // Whole crew dead on a leg, Carrier not devoured: time the ghosts get to come back (user, 2026-11-29).
        private const float LastGhostGraceSeconds = 11f;
        // A dead body that never becomes a ghost (devour race, lost owner) must not hold the run open.
        private const float GhostEntryTimeoutSeconds = 10f;
        private const float GracePollSeconds = 0.2f;

        private readonly IRuntimeRegistry _registry;
        private readonly INetworkSceneTransitioner _transitioner;
        private readonly IGameStartFlowCoordinator _gameStartFlow;
        private readonly SessionExitGate _exitGate;
        private readonly Lazy<IGameRestartService> _restart = new(() => ServiceLocator.Resolve<IGameRestartService>());
        private readonly Lazy<IInputWriteService> _input = new(() => ServiceLocator.Resolve<IInputWriteService>());
        private readonly Lazy<IGameStateWriteService> _gameState = new(() => ServiceLocator.Resolve<IGameStateWriteService>());
        private readonly Lazy<ISceneFlowService> _sceneFlow = new(() => ServiceLocator.Resolve<ISceneFlowService>());
        private readonly Lazy<ILobbyWriteService> _lobbyWrite = new(() => ServiceLocator.Resolve<ILobbyWriteService>());
        private readonly Lazy<ILobbyReadService> _lobbyRead = new(() => ServiceLocator.Resolve<ILobbyReadService>());
        private readonly Lazy<IConnectionWatchdogService> _watchdog = new(() => ServiceLocator.Resolve<IConnectionWatchdogService>());

        private readonly CancellationTokenSource _cts = new();
        private CompositeDisposable _disposables = new();
        private GameRestartRelay _relay;
        private bool _serverEnding;
        private bool _graceRunning;
        private int _deathSerial; // server: deaths so far; a new one during the grace means a revive came between

        public bool IsInitialized { get; private set; }

        public RunEndCoordinator(IRuntimeRegistry registry, INetworkSceneTransitioner transitioner,
            IGameStartFlowCoordinator gameStartFlow, SessionExitGate exitGate)
        {
            Guard.SafeFieldAssigning(ref _registry, registry);
            Guard.SafeFieldAssigning(ref _transitioner, transitioner);
            Guard.SafeFieldAssigning(ref _gameStartFlow, gameStartFlow);
            Guard.SafeFieldAssigning(ref _exitGate, exitGate);
        }

        public void Initialize()
        {
            if (IsInitialized) return;
            IsInitialized = true;
            _disposables.Add(_registry.Subscribe<GameRestartRelay>(AttachRelay, DetachRelay));
            _disposables.Add(_registry.Subscribe<PlayerHealth>(
                onAdd: h => h.OnDied += HandleDied,
                onRemove: h =>
                {
                    h.OnDied -= HandleDied;
                    // A living contributor who left mid-run may have been the last one standing.
                    ServerCheckNextFrameAsync().Forget();
                }));
        }

        public void Dispose()
        {
            CTSExtensions.SafeCancel(_cts);
            DetachRelay(_relay);
            DisposableExtensions.SafeDispose(ref _disposables);
        }

        private void AttachRelay(GameRestartRelay relay)
        {
            DetachRelay(_relay);
            _relay = relay;
            _relay.RunEndRequested += HandleRunEndRequested;
        }

        private void DetachRelay(GameRestartRelay relay)
        {
            if (relay == null || relay != _relay) return;
            _relay.RunEndRequested -= HandleRunEndRequested;
            _relay = null;
        }

        // ─── Server: is the crew lost? ───────────────────────────────────────────

        private void HandleDied(PlayerHealth health)
        {
            if (!health.IsServer) return;
            _deathSerial++;
            // A death at a station is a bug, never a run end: back at the altar well, as often as it happens.
            if (StationRespawn.IsSheltered(_registry))
            {
                ServerReviveAtStationAsync(health).Forget();
                return;
            }
            ServerCheckCrewLost();
        }

        private async UniTaskVoid ServerReviveAtStationAsync(PlayerHealth health)
        {
            if (await UniTask.Delay(TimeSpan.FromSeconds(DeathViewSeconds), DelayType.Realtime, cancellationToken: _cts.Token)
                    .SuppressCancellationThrow()) return;
            if (health == null || !health.IsSpawned || !health.IsDead) return;
            if (!StationRespawn.IsSheltered(_registry))
            {
                // The train left (or is being devoured) while the body lay there: the normal rules apply now.
                ServerCheckCrewLost();
                return;
            }
            Debug.Log($"[{nameof(RunEndCoordinator)}] Player {health.OwnerClientId} died at a station ({health.DeathCause}): reviving in the station respawn zone.");
            health.Server_Revive();
        }

        private async UniTaskVoid ServerCheckNextFrameAsync()
        {
            if (await UniTask.Yield(PlayerLoopTiming.Update, _cts.Token).SuppressCancellationThrow()) return;
            ServerCheckCrewLost();
        }

        private void ServerCheckCrewLost()
        {
            if (!ServerMayEndRun()) return;
            if (!IsCrewDead()) return;

            if (IsCarrierLost())
            {
                ServerEndRunAsync(CrewLossCause.CarrierDevoured).Forget();
                return;
            }
            // Nobody alive but the Carrier rolls on: the last ghosts get a moment (docking or a coffin brings one back).
            if (!_graceRunning) ServerLastGhostGraceAsync().Forget();
        }

        private bool ServerMayEndRun(bool shelterBlocks = true)
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsServer || !nm.IsListening || _serverEnding) return false;
            if (!SceneManager.GetSceneByName(ScenesKeys.Game).isLoaded) return false;
            if (_restart.Value.IsRestarting || _restart.Value.RestartsInPlaceOnGameEnd) return false;
            if (DevLaunchSettingsSO.DefeatDisabledActive) return false; // dev: the run goes on as is
            // Station deaths are revived, see HandleDied.
            return !shelterBlocks || !StationRespawn.IsSheltered(_registry);
        }

        /// <summary>Player objects exist and every one of them is dead (ghosts included).</summary>
        private bool IsCrewDead()
        {
            int total = 0;
            foreach (PlayerHealth health in _registry.GetAll<PlayerHealth>())
            {
                if (health == null || !health.IsSpawned) continue;
                total++;
                if (!health.IsDead) return false;
            }
            // No player objects at all: the run is being torn down (leave, restart), not lost.
            return total > 0;
        }

        /// <summary>
        /// The whole crew is dead on a leg and the Carrier is not being devoured: once every dead contributor is a ghost,
        /// they get LastGhostGraceSeconds. A revive (the Carrier docks, a coffin) cancels it; the next all-dead moment
        /// starts a fresh one. The Persecutor taking the Carrier meanwhile ends the run at once.
        /// </summary>
        private async UniTaskVoid ServerLastGhostGraceAsync()
        {
            _graceRunning = true;
            NetworkManager nm = NetworkManager.Singleton;
            double ghostWaitUntil = GameClock.ServerNow(nm) + GhostEntryTimeoutSeconds;
            double endsAt = 0d;
            int deathSerial = _deathSerial;
            try
            {
                Debug.Log($"[{nameof(RunEndCoordinator)}] Nobody is alive, the Carrier rolls on: last-ghost grace of {LastGhostGraceSeconds:F0} s.");
                while (true)
                {
                    if (await UniTask.Delay(TimeSpan.FromSeconds(GracePollSeconds), DelayType.Realtime, cancellationToken: _cts.Token)
                            .SuppressCancellationThrow()) return;
                    if (!ServerMayEndRun(shelterBlocks: false) || !IsCrewDead())
                    {
                        Debug.Log($"[{nameof(RunEndCoordinator)}] Last-ghost grace over: a contributor is back (or the run is no longer losable here).");
                        return;
                    }
                    if (IsCarrierLost())
                    {
                        ServerEndRunAsync(CrewLossCause.CarrierDevoured).Forget();
                        return;
                    }

                    double now = GameClock.ServerNow(nm);
                    if (StationRespawn.IsSheltered(_registry))
                    {
                        // The Carrier is arriving: the dock revives the dead (CrewLossLedger). The clock waits, and keeps
                        // watching in case the Persecutor takes the Carrier before that.
                        if (endsAt > 0d) SetGhostCountdown(0d);
                        endsAt = 0d;
                        ghostWaitUntil = now + GhostEntryTimeoutSeconds;
                        continue;
                    }
                    if (deathSerial != _deathSerial)
                    {
                        // Somebody came back and died again between two polls: a fresh grace.
                        deathSerial = _deathSerial;
                        endsAt = 0d;
                        ghostWaitUntil = now + GhostEntryTimeoutSeconds;
                        SetGhostCountdown(0d);
                    }
                    if (endsAt <= 0d)
                    {
                        // The clock starts when the last body has turned into a ghost (or it never will).
                        if (!AllDeadAreGhosts() && now < ghostWaitUntil) continue;
                        endsAt = now + LastGhostGraceSeconds;
                        SetGhostCountdown(endsAt);
                    }
                    if (now < endsAt) continue;

                    ServerEndRunAsync(CrewLossCause.CrewLost).Forget();
                    return;
                }
            }
            finally
            {
                _graceRunning = false;
                if (!_serverEnding) SetGhostCountdown(0d);
            }
        }

        private bool AllDeadAreGhosts()
        {
            foreach (PlayerGhost ghost in _registry.GetAll<PlayerGhost>())
                if (ghost != null && ghost.IsSpawned && !ghost.IsGhost) return false;
            return true;
        }

        private void SetGhostCountdown(double serverTime)
        {
            foreach (PlayerGhost ghost in _registry.GetAll<PlayerGhost>())
                if (ghost != null) ghost.Server_SetShiftEndsAt(serverTime);
        }

        private bool IsCarrierLost()
        {
            if (_registry.TryGetFirst(out PersecutorMonster monster) && monster.IsTrainDoomed) return true;
            return Object.FindAnyObjectByType<TrainAuthority>() == null;
        }

        private async UniTaskVoid ServerEndRunAsync(CrewLossCause cause)
        {
            _serverEnding = true;
            try
            {
                Debug.Log($"[{nameof(RunEndCoordinator)}] ☠️ The crew is lost ({cause}). Ending the run.");
                await UniTask.Delay(TimeSpan.FromSeconds(DeathViewSeconds), DelayType.Realtime, cancellationToken: _cts.Token);

                if (_relay == null || !_relay.IsSpawned)
                {
                    Debug.LogError($"[{nameof(RunEndCoordinator)}] GameRestartRelay is not spawned: the lost run cannot be ended for the crew.");
                    return;
                }
                _relay.Server_EndRun(cause, UnityEngine.Random.Range(1000, 10000));

                // Every machine covers its screen and writes its report before its player object goes away.
                await UniTask.Delay(TimeSpan.FromSeconds(ReportSeconds), DelayType.Realtime, cancellationToken: _cts.Token);
                GameSessionCleanup.ServerDespawnGame(_relay.NetworkObject);
                // One frame so the despawns go out before the unload event.
                await UniTask.Yield(PlayerLoopTiming.Update, _cts.Token);
                if (!_transitioner.Server_StartReturnTransition())
                    Debug.LogError($"[{nameof(RunEndCoordinator)}] Game could not be unloaded for the crew: everyone will fall back to a full leave.");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                Debug.LogError($"[{nameof(RunEndCoordinator)}] Ending the lost run failed on the host.");
            }
            finally
            {
                _serverEnding = false;
            }
        }

        // ─── Every machine: back to the crew form ────────────────────────────────

        private void HandleRunEndRequested(CrewLossCause cause, int incidentNumber)
        {
            if (!_exitGate.TryEnter())
            {
                Debug.Log($"[{nameof(RunEndCoordinator)}] Run end ignored: this machine is already leaving the session.");
                return;
            }
            ReturnToCrewFormAsync(cause, incidentNumber).Forget();
        }

        private async UniTaskVoid ReturnToCrewFormAsync(CrewLossCause cause, int incidentNumber)
        {
            CancellationToken ct = _cts.Token;
            ServiceLocator.TryResolve(out ILoadingScreenService loadingScreen);
            bool screenShown = false;
            try
            {
                _input.Value.SetActionMapToBlocked();
                PostReport(cause, incidentNumber);

                if (loadingScreen != null)
                {
                    try
                    {
                        await loadingScreen.BeginReturnToMenuAsync(ct);
                        screenShown = true;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Debug.LogException(ex);
                        Debug.LogError($"[{nameof(RunEndCoordinator)}] Return screen failed to show — returning without it.");
                    }
                }
                else
                {
                    Debug.LogWarning($"[{nameof(RunEndCoordinator)}] ILoadingScreenService not found — returning without the return screen.");
                }

                bool stillInSession = await WaitForGameUnloadAsync(ct);
                if (stillInSession)
                {
                    _transitioner.ResetAfterReturn();
                }
                else
                {
                    // Host gone or the unload never came: leave for good, the report still waits in the menu.
                    Debug.LogWarning($"[{nameof(RunEndCoordinator)}] The session did not survive the return — leaving the crew.");
                    try
                    {
                        await _lobbyWrite.Value.LeaveLobbyAndShutdownNetworkManagerAsync(_lobbyRead.Value.CurrentActualLobby);
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[{nameof(RunEndCoordinator)}] Leave after a failed return threw — continuing to MainMenu: {ex}");
                    }
                    _watchdog.Value.TryConsumePendingSessionEnd(out _);
                    _transitioner.ResetTransitionState();
                }

                _gameStartFlow.ResetForNewSession();
                _input.Value.SetActionMapToUI();
                _gameState.Value.ManuallySetState(GameState.MainMenu);
                await _sceneFlow.Value.TransitionToAsync(ScenesKeys.MainMenu);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                Debug.LogError($"[{nameof(RunEndCoordinator)}] Return to the crew form failed.");
            }
            finally
            {
                if (screenShown && loadingScreen != null) loadingScreen.EndReturnToMenuAsync(_cts.Token).Forget();
                _exitGate.Exit();
            }
        }

        /// <summary>True once Game is unloaded with NGO still running; false if the session died or the host never unloaded it.</summary>
        private static async UniTask<bool> WaitForGameUnloadAsync(CancellationToken ct)
        {
            float deadline = Time.realtimeSinceStartup + UnloadTimeoutSeconds;
            while (true)
            {
                NetworkManager nm = NetworkManager.Singleton;
                if (nm == null || !nm.IsListening) return false;
                if (!SceneManager.GetSceneByName(ScenesKeys.Game).IsValid()) return true;
                if (Time.realtimeSinceStartup > deadline) return false;
                await UniTask.Yield(PlayerLoopTiming.Update, ct);
            }
        }

        // ─── The report ──────────────────────────────────────────────────────────

        private void PostReport(CrewLossCause cause, int incidentNumber)
        {
            if (!ServiceLocator.TryResolve(out IShiftReportService shift))
            {
                Debug.LogError($"[{nameof(RunEndCoordinator)}] IShiftReportService is not registered: no shift report.");
                return;
            }

            // Closes the stats run now (the locomotive may still exist); a devoured one already closed it on despawn.
            PlayerRunStatsRecorder recorder = Object.FindAnyObjectByType<PlayerRunStatsRecorder>();
            if (recorder != null) recorder.EndRun();

            var report = new ShiftReport
            {
                IncidentNumber = incidentNumber,
                TeamCause = cause,
                ShiftRecorded = shift.HasShift,
                DaysWorked = shift.Days,
                Meters = shift.Meters,
                LastRepository = shift.Repository,
                Seconds = shift.Seconds,
                MoneyIssued = shift.Money,
                SovereignsEarned = shift.Sovereigns,
            };
            // EndRun above flushed the last report, so the record already holds this run.
            if (shift.HasShift && ServiceLocator.TryResolve(out IPlayerStatsService stats))
            {
                double best = stats.Current.BestRunMeters;
                report.NewRecord = best >= shift.BestMetersBefore + 1.0; // whole meters: odometer jitter is no record
                report.RecordMeters = best;
                report.PreviousRecordMeters = shift.BestMetersBefore;
            }

            Dictionary<ulong, string> names = ServiceLocator.TryResolve(out IPlayerRegistry players) && players.AllPlayers != null
                ? players.AllPlayers.GroupBy(p => p.ClientId).ToDictionary(g => g.Key, g => g.First().Nickname.ToString())
                : new Dictionary<ulong, string>();

            foreach (PlayerHealth health in _registry.GetAll<PlayerHealth>().OrderBy(h => h.OwnerClientId))
            {
                if (health == null || !health.IsSpawned) continue;
                string fate = DescribeFate(health);
                if (health.IsOwner) report.PersonalFate = fate;
                string name = names.TryGetValue(health.OwnerClientId, out string n) && !string.IsNullOrWhiteSpace(n)
                    ? n : Loc.F("CONTRIBUTOR {0}", health.OwnerClientId);
                report.Crew.Add(new ShiftReportCrewLine(name, fate, health.IsOwner));
            }
            report.PersonalFate ??= "NOT ABOARD AT THE END OF THE SHIFT";

            shift.ResetShift();
            shift.Post(report);
            Debug.Log($"[{nameof(RunEndCoordinator)}] Shift report #{incidentNumber}: {cause}, {report.PersonalFate}, " +
                      $"{report.Meters:F0} m, day {report.DaysWorked}, +{report.SovereignsEarned} Sovereigns.");
        }

        private static string DescribeFate(PlayerHealth health) => !health.IsDead ? "STILL ON DUTY" : health.DeathCause switch
        {
            PlayerDeathCause.VoidHorizon => "TAKEN BY THE PERSECUTOR",
            PlayerDeathCause.TrainDevoured => "LOST WITH THE CARRIER",
            PlayerDeathCause.GameOverPull => "PULLED IN AFTER THE CARRIER",
            PlayerDeathCause.Damage => "FATAL INJURIES",
            PlayerDeathCause.Debug => "REMOVED FOR A TEST",
            PlayerDeathCause.HeatLoss => "BODY HEAT EXHAUSTED",
            PlayerDeathCause.Knife => "KNIFE WOUNDS",
            PlayerDeathCause.Owl => "STRUCK FROM ABOVE",
            PlayerDeathCause.MeatDogs => "MAULED BY THE PACK",
            _ => "CAUSE NOT ESTABLISHED",
        };
    }
}
