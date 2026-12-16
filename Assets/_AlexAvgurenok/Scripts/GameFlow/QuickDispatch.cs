using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Unity.Services.Lobbies.Models;
using UnityEngine;
using Avgurenok.Gameplay;

namespace Avgurenok.GameFlow
{
    /// <summary>
    /// One-click matchmaking for impatient players. In order, each step under a hard time limit:
    /// join the fullest open crew (best link breaks ties) → open a public crew and start the run alone at
    /// once → a local solo run (desktop only). Never shows an error between steps; only the caller decides
    /// what the final outcome looks like. Owned by LobbyFlowCoordinator, which runs it under its lock.
    /// </summary>
    internal sealed class QuickDispatch
    {
        public enum Outcome
        {
            Cancelled,
            /// <summary>In a crew that is waiting in its form; the player readies up like after any join.</summary>
            JoinedCrew,
            /// <summary>Alone in a fresh public lobby: the caller starts the run.</summary>
            HostingCrew,
            /// <summary>Local host without Lobby/Relay: the caller starts the run.</summary>
            HostingSolo,
            Failed,
        }

        private static readonly TimeSpan SignInLimit = TimeSpan.FromSeconds(8);
        private static readonly TimeSpan QueryLimit = TimeSpan.FromSeconds(6);
        // The list does not wait for QoS longer than this; ratings then fall back to geography.
        private static readonly TimeSpan LinkMeasureLimit = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan JoinLimit = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan CreateLimit = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan SoloLimit = TimeSpan.FromSeconds(20);
        private const int MaxJoinAttempts = 2;
        // A crew this close to its host's idle close is about to vanish under the newcomer.
        private static readonly TimeSpan IdleCloseMargin = TimeSpan.FromMinutes(3);

        private readonly ILobbyWriteService _lobbyWrite;
        private readonly ILobbyReadService _lobbyRead;
        private readonly IAuthenticator _authenticator;
        private readonly IConnectionQualityService _quality;
        private readonly TimeSpan _hostIdleLimit;

        // Lobby id → player count when we left it. Skipped until it holds more players than that.
        private readonly Dictionary<string, int> _leftAtCount = new();
        private CancellationTokenSource _cts;

        public bool IsRunning => _cts != null;

        public QuickDispatch(ILobbyWriteService lobbyWrite, ILobbyReadService lobbyRead, IAuthenticator authenticator,
            IConnectionQualityService quality, TimeSpan hostIdleLimit)
        {
            _lobbyWrite = lobbyWrite;
            _lobbyRead = lobbyRead;
            _authenticator = authenticator;
            _quality = quality;
            _hostIdleLimit = hostIdleLimit;
        }

        public void Cancel() => CTSExtensions.SafeCancel(_cts);

        /// <summary>Remember a crew we walked out of: a sleeping host must not get us back on the next click.</summary>
        public void RememberLeft(Lobby lobby, string myPlayerId)
        {
            if (lobby == null || string.IsNullOrEmpty(lobby.Id) || lobby.HostId == myPlayerId) return;
            int othersLeft = lobby.Players?.Count(p => p.Id != myPlayerId) ?? 0;
            _leftAtCount[lobby.Id] = _leftAtCount.TryGetValue(lobby.Id, out int known) ? Math.Max(known, othersLeft) : othersLeft;
        }

        /// <summary>A crew whose host removed us is never offered again this session.</summary>
        public void RememberKicked(Lobby lobby)
        {
            if (lobby != null && !string.IsNullOrEmpty(lobby.Id)) _leftAtCount[lobby.Id] = int.MaxValue;
        }

        /// <param name="status">Shown on the wait slip as the steps go by.</param>
        public async UniTask<Outcome> RunAsync(string nickname, string newLobbyName, Action<string> status)
        {
            using var cts = new CancellationTokenSource();
            _cts = cts;
            CancellationToken ct = cts.Token;
            try
            {
                // Offline Netcode boot: no UGS behind the stub sign-in, so go straight to the solo run.
                if (!DevLaunchSettingsSO.BootedOffline && await TrySignInAsync(ct))
                {
                    status(Loc.T("LOOKING FOR AN OPEN CREW"));
                    foreach (Lobby crew in await FindCrewsAsync(ct))
                    {
                        status(Loc.F("BOARDING CREW {0}", crew.Name));
                        if (await TryWithinAsync(() => _lobbyWrite.JoinLobbyByIdAsync(crew.Id, nickname), JoinLimit, ct))
                            return Outcome.JoinedCrew;
                        Debug.Log($"Flow: quick dispatch — could not board {crew.Id}, trying the next option.");
                    }

                    status(Loc.T("NO OPEN CREW. STARTING A NEW RUN"));
                    if (await TryWithinAsync(() => _lobbyWrite.CreateOpenLobbyAsync(newLobbyName, nickname), CreateLimit, ct))
                        return Outcome.HostingCrew;
                }

                if (!DevLaunchSettingsSO.SoloHostSupported)
                    return Outcome.Failed;

                status(Loc.T("NO CONNECTION. STARTING A SOLO RUN"));
                return await TryWithinAsync(() => _lobbyWrite.StartOfflineHostAsync(nickname), SoloLimit, ct)
                    ? Outcome.HostingSolo
                    : Outcome.Failed;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Outcome.Cancelled;
            }
            finally
            {
                _cts = null;
            }
        }

        private async UniTask<bool> TrySignInAsync(CancellationToken ct)
        {
            using var cts = CTSExtensions.CreateTimeoutCts(SignInLimit, ct);
            try
            {
                await _authenticator.EnsureServicesInitializedAsync(cts.Token);
                return _authenticator.IsSignedIn;
            }
            catch (Exception ex)
            {
                ct.ThrowIfCancellationRequested();
                Debug.LogWarning($"Flow: quick dispatch — sign-in failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>Joinable public crews, fullest first, best link among equals. Empty if the query fails.</summary>
        private async UniTask<List<Lobby>> FindCrewsAsync(CancellationToken ct)
        {
            using var measureCts = CTSExtensions.CreateTimeoutCts(LinkMeasureLimit, ct);
            UniTask measure = _quality.WarmUpAsync(measureCts.Token).SuppressCancellationThrow();

            List<Lobby> lobbies;
            try
            {
                lobbies = await _lobbyWrite.QueryJoinableLobbiesAsync(QueryLimit, ct);
            }
            catch (Exception ex)
            {
                ct.ThrowIfCancellationRequested();
                Debug.LogWarning($"Flow: quick dispatch — crew list unavailable: {ex.Message}");
                lobbies = new List<Lobby>();
            }
            await measure;

            string me = _authenticator.PlayerId;
            return lobbies
                .Where(l => l.HostId != me
                            && !LobbyFacts.HasPassword(l)
                            && LobbyFacts.HasFreeSeat(l)
                            && LobbyFacts.PlayerCount(l) > 0
                            && LobbyFacts.Age(l) < _hostIdleLimit - IdleCloseMargin
                            && !(_leftAtCount.TryGetValue(l.Id, out int leftAt) && LobbyFacts.PlayerCount(l) <= leftAt))
                .OrderByDescending(LobbyFacts.PlayerCount)
                .ThenBy(_quality.EstimateRttMs)
                .Take(MaxJoinAttempts)
                .ToList();
        }

        /// <summary>
        /// Runs a LobbyManager connect with a hard limit. Past the limit (or on cancel) the leave call cancels
        /// the connect, which rolls itself back. False on failure or timeout; throws only on cancel.
        /// </summary>
        private async UniTask<bool> TryWithinAsync(Func<UniTask> connect, TimeSpan limit, CancellationToken ct)
        {
            UniTask attempt = UniTask.Create(connect).Preserve();
            using var limitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            UniTask<bool> expired = UniTask.Delay(limit, DelayType.Realtime, PlayerLoopTiming.Update, limitCts.Token)
                .SuppressCancellationThrow().ContinueWith(cancelled => !cancelled);

            int first = await UniTask.WhenAny(attempt, expired.AsUniTask());
            if (first == 0)
            {
                limitCts.Cancel();
                try
                {
                    await attempt;
                    return _lobbyRead.SessionState == LobbySessionState.InLobby;
                }
                catch (Exception ex)
                {
                    ct.ThrowIfCancellationRequested();
                    Debug.LogWarning($"Flow: quick dispatch step failed: {ex.Message}");
                    return false;
                }
            }

            Debug.LogWarning(ct.IsCancellationRequested
                ? "Flow: quick dispatch cancelled by the player."
                : $"Flow: quick dispatch step took longer than {limit.TotalSeconds:0} s, abandoning it.");
            await _lobbyWrite.LeaveLobbyAndShutdownNetworkManagerAsync(_lobbyRead.CurrentActualLobby);
            try { await attempt; } catch { /* rolled back by the leave */ }
            ct.ThrowIfCancellationRequested();
            return false;
        }
    }
}
