using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unity.Services.Authentication;
using Unity.Services.Lobbies;
using Unity.Services.Lobbies.Models;
using Unity.Services.Relay;
using Unity.Services.Relay.Models;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// Cloud half of connecting: Relay allocation, NGO start (via INetworkManagerStarter) and Lobby.
    /// On error or cancellation, anything already created in the cloud is cleaned up here;
    /// LobbyManager owns only local state.
    /// The Lobby/Relay SDKs ignore CancellationToken: cancelling abandons the wait, but the HTTP
    /// request still lands. Resource-creating results that arrive after cancellation are released
    /// (see ReleaseLateLobbyAsync), otherwise an orphan lobby or ghost player remains.
    /// </summary>
    internal class LobbyGenerator : ILobbyGenerator
    {
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private readonly INetworkManagerStarter _relay;
        private readonly IAuthenticator _authenticator;

        private CancellationTokenSource _heartbeatCts; // Cancelled on leave/delete to stop the heartbeat loop.
        private const float HEARTBEAT_INTERVAL = 13f;

        /// <summary>How many times to re-query the lobby if it has no RelayJoinCode yet.</summary>
        private const int RELAY_CODE_POLL_ATTEMPTS = 5;
        private static readonly TimeSpan RELAY_CODE_POLL_INTERVAL = TimeSpan.FromSeconds(1.5);

        /// <summary>Timeout for best-effort cleanup (delete/leave) when the main token is already cancelled.</summary>
        private static readonly TimeSpan CLEANUP_TIMEOUT = TimeSpan.FromSeconds(8);

        private readonly bool _enableHeartbeatLog = false;

        private readonly Lazy<IWorldSeedService> _worldSeed = new(() => ServiceLocator.Resolve<IWorldSeedService>());

        internal LobbyGenerator(INetworkManagerStarter relay, IAuthenticator authenticator)
        {
            Guard.SafeFieldAssigning(ref _relay, relay);
            Guard.SafeFieldAssigning(ref _authenticator, authenticator);
        }

        public UniTask<Lobby> CreateLobbyAndHostAsync(string lobbyName, int maxPlayers, string nickname, bool isPrivate, CancellationToken ct = default)
            => CreateLobbyAndHostCoreAsync(lobbyName, maxPlayers, nickname, isPrivate, password: null, ct);

        public UniTask<Lobby> CreatePasswordLobbyAndHostAsync(string lobbyName, int maxPlayers, string nickname, string password, CancellationToken ct = default)
            => CreateLobbyAndHostCoreAsync(lobbyName, maxPlayers, nickname, isPrivate: false, password, ct);

        public UniTask<Lobby> JoinLobbyByIdAndConnectAsync(string lobbyId, string nickname, CancellationToken ct = default)
            => JoinLobbyByIdOrCodeAndConnectAsync(lobbyId, isCode: false, nickname, ct);

        public UniTask<Lobby> JoinLobbyByCodeAndConnectAsync(string lobbyCode, string nickname, CancellationToken ct = default)
            => JoinLobbyByIdOrCodeAndConnectAsync(lobbyCode, isCode: true, nickname, ct);

        public async UniTask<Lobby> JoinPasswordLobbyByIdAndConnectAsync(string lobbyId, string nickname, string password, CancellationToken ct = default)
        {
            await _authenticator.EnsureServicesInitializedAsync(ct);
            Lobby lobby = await LobbyService.Instance.GetLobbyAsync(lobbyId).AsUniTask().AttachExternalCancellation(ct);

            bool passwordValid = lobby.Data != null
                && lobby.Data.TryGetValue(Keys.Password, out DataObject passwordObj)
                && passwordObj.Value == password;

            if (!passwordValid)
                throw new InvalidOperationException("Incorrect lobby password.");
            return await JoinLobbyByIdAndConnectAsync(lobbyId, nickname, ct);
        }

        /// <summary>
        /// The host deletes the lobby (clients get LobbyDeleted and leave cleanly); removing itself
        /// would migrate host to a random client with no NGO host. A client just leaves.
        /// No _gate: leaving must not wait on a stuck create/join (LobbyManager cancels it).
        /// </summary>
        public async UniTask LeaveLobbyAsync(Lobby lobby, CancellationToken ct = default)
        {
            StopHeartbeat();
            if (lobby == null) return;

            await _authenticator.EnsureServicesInitializedAsync(ct);
            string myId = AuthenticationService.Instance.PlayerId;

            try
            {
                if (lobby.HostId == myId)
                {
                    await LobbyService.Instance.DeleteLobbyAsync(lobby.Id).AsUniTask().AttachExternalCancellation(ct);
                    Debug.Log($"[{nameof(LobbyGenerator)}] Lobby {lobby.Id} deleted by host.");
                }
                else
                {
                    await LobbyService.Instance.RemovePlayerAsync(lobby.Id, myId).AsUniTask().AttachExternalCancellation(ct);
                    Debug.Log($"[{nameof(LobbyGenerator)}] Left lobby {lobby.Id}.");
                }
            }
            catch (LobbyServiceException ex) when (IsLobbyGone(ex))
            {
                // Lobby is already gone (or we are no longer in it).
            }
        }

        public void StartHeartbeat(string lobbyId, float interval)
        {
            StopHeartbeat();
            _heartbeatCts = new CancellationTokenSource();
            HeartbeatLoopAsync(lobbyId, interval, _heartbeatCts.Token).Forget();
        }

        public void StopHeartbeat() => CTSExtensions.SafeCancelAndDispose(ref _heartbeatCts);

        private async UniTask<Lobby> CreateLobbyAndHostCoreAsync(
            string lobbyName, int maxPlayers, string nickname, bool isPrivate, string password, CancellationToken ct)
        {
            await _gate.WaitAsync(ct);
            try
            {
                await _authenticator.EnsureServicesInitializedAsync(ct);

                // We pick the region ourselves (Relay's IP-based pick misfires on web/VPN). Each attempt is a
                // NEW allocation in the next region, since retrying a region that ignores BIND is useless.
                // Abandoned allocations need no cleanup: Relay frees unconnected allocations itself.
                IReadOnlyList<string> regions = await RelayRegionSelector.GetCandidateRegionsAsync(ct);
                Allocation allocation = null;
                string relayJoinCode = null;
                Exception lastHostError = null;

                for (int i = 0; i < regions.Count; i++)
                {
                    string region = regions[i];
                    try
                    {
                        allocation = await RetryHelper.ExecuteAsync<Allocation>(
                            () => RelayService.Instance.CreateAllocationAsync(maxPlayers, region).AsUniTask().AttachExternalCancellation(ct),
                            new RetryOptions(
                                maxRetries: 2,
                                delayMs: 1500,
                                delayStrategy: RetryDelayStrategy.Linear,
                                shouldRetry: ex => ex is RelayServiceException rse && IsTransientRelayError(rse),
                                onRetry: (ex, attempt, max) =>
                                Debug.LogWarning($"Relay allocation in {region}: attempt {attempt}/{max} failed: {ex.Message}")
                                ),
                            ct);

                        relayJoinCode = await RetryHelper.ExecuteAsync<string>(
                            () => RelayService.Instance.GetJoinCodeAsync(allocation.AllocationId).AsUniTask().AttachExternalCancellation(ct),
                            new RetryOptions(maxRetries: 3, delayMs: 1000, delayStrategy: RetryDelayStrategy.Linear,
                                shouldRetry: ex => ex is RelayServiceException),
                            ct);
                        if (string.IsNullOrWhiteSpace(relayJoinCode))
                            throw new InvalidOperationException("Relay returned an empty join code.");

                        // NGO host before the lobby so no hostless lobby ever shows up in the list.
                        // On error/cancel the starter shuts NetworkManager down itself.
                        await _relay.StartHostWithAllocationAsync(allocation, ct);

                        RelayRegionSelector.ReportSuccess(allocation.Region);
                        Debug.Log($"[{nameof(LobbyGenerator)}] Relay host is up in region '{allocation.Region}' (requested '{region}', {i + 1}/{regions.Count}).");
                        lastHostError = null;
                        break;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        lastHostError = ex;
                        RelayRegionSelector.ReportFailure(region);
                        Debug.LogWarning($"[{nameof(LobbyGenerator)}] Relay host failed in region '{region}' ({i + 1}/{regions.Count}): {ex.Message}");
                    }
                }

                if (lastHostError != null)
                    throw lastHostError;

                var lobbyData = new Dictionary<string, DataObject>
                {
                    { Keys.RelayJoinCode, new DataObject(DataObject.VisibilityOptions.Public, relayJoinCode) },
                    // Photon voice has its own regions; per-player best-region would split players into
                    // different rooms, so the host's region is the shared anchor. Public: the crew list rates links by it.
                    { Keys.RelayRegion, new DataObject(DataObject.VisibilityOptions.Public, allocation.Region ?? string.Empty) },
                    { Keys.HostRelayRttMs, new DataObject(DataObject.VisibilityOptions.Public,
                        RelayRegionSelector.TryGetMeasuredRtt(allocation.Region, out int hostRtt) ? hostRtt.ToString() : string.Empty) },
                    // Empty string = public lobby without a password.
                    { Keys.Password, new DataObject(DataObject.VisibilityOptions.Public, string.Empty) },
                    // Clients receive the world seed on join, long before Game loads, and build the host's world.
                    { Keys.WorldSeed, new DataObject(DataObject.VisibilityOptions.Member, SeedGenerator.Format(_worldSeed.Value.CreateNewSeed())) }
                };

                if (password != null)
                    lobbyData[Keys.Password] = new DataObject(DataObject.VisibilityOptions.Public, password);

                var options = new CreateLobbyOptions
                {
                    IsLocked = false,
                    IsPrivate = isPrivate,
                    Data = lobbyData,
                    Player = BuildLocalPlayer(nickname, allocation.AllocationId.ToString())
                };

                Task<Lobby> createTask = LobbyService.Instance.CreateLobbyAsync(lobbyName, maxPlayers, options);
                Lobby lobby = await AwaitOrReleaseLateAsync(createTask, asHost: true, ct);

                if (ct.IsCancellationRequested)
                {
                    await DeleteLobbyQuietlyAsync(lobby.Id);
                    ct.ThrowIfCancellationRequested();
                }

                Debug.Log($"Lobby created: {lobby.Id}  code: {lobby.LobbyCode}  password: {password != null}");
                StartHeartbeat(lobby.Id, HEARTBEAT_INTERVAL);
                return lobby;
            }
            catch (OperationCanceledException)
            {
                StopHeartbeat();
                throw;
            }
            catch (Exception ex)
            {
                Debug.LogError($"CreateLobbyAndHost failed: {ex}");
                StopHeartbeat();
                throw;
            }
            finally
            {
                _gate.Release();
            }
        }

        private async UniTask<Lobby> JoinLobbyByIdOrCodeAndConnectAsync(string idOrCode, bool isCode, string nickname, CancellationToken ct)
        {
            await _gate.WaitAsync(ct);
            Lobby lobby = null;
            try
            {
                await _authenticator.EnsureServicesInitializedAsync(ct);

                var playerOptions = BuildLocalPlayer(nickname);

                Task<Lobby> joinTask = isCode
                    ? LobbyService.Instance.JoinLobbyByCodeAsync(idOrCode, new JoinLobbyByCodeOptions { Player = playerOptions })
                    : LobbyService.Instance.JoinLobbyByIdAsync(idOrCode, new JoinLobbyByIdOptions { Player = playerOptions });
                lobby = await AwaitOrReleaseLateAsync(joinTask, asHost: false, ct);

                Debug.Log($"Joined lobby {lobby.Id}, host: {lobby.HostId}");

                // The host writes RelayJoinCode on creation, so it is usually present; poll for stale/odd lobbies.
                for (int i = 0; i < RELAY_CODE_POLL_ATTEMPTS && !HasRelayJoinCode(lobby); i++)
                {
                    Debug.Log("[LobbyGenerator] Retrying get RelayJoinCode...");
                    await UniTask.Delay(RELAY_CODE_POLL_INTERVAL, DelayType.Realtime, PlayerLoopTiming.Update, ct);
                    lobby = await LobbyService.Instance.GetLobbyAsync(lobby.Id).AsUniTask().AttachExternalCancellation(ct);
                }

                if (!HasRelayJoinCode(lobby))
                    throw new InvalidOperationException("RelayJoinCode not found after retries.");
                string relayJoinCode = lobby.Data[Keys.RelayJoinCode].Value;
                ApplyWorldSeedFromLobby(lobby);

                JoinAllocation allocation = await RetryHelper.ExecuteAsync<JoinAllocation>(
                   () => RelayService.Instance.JoinAllocationAsync(relayJoinCode).AsUniTask().AttachExternalCancellation(ct),
                   new RetryOptions(
                       maxRetries: 4,
                       delayMs: 3000,
                       delayStrategy: RetryDelayStrategy.Exponential,
                       shouldRetry: ex => ex is RelayServiceException,
                       onRetry: (ex, attempt, max) =>
                       Debug.LogWarning($"Relay attempt {attempt}/{max} failed: {ex.Message}")
                       ),
                   ct);

                // On error/cancel the starter shuts NetworkManager down itself.
                await _relay.StartClientWithAllocationAsync(allocation, ct);

                await BindClientAllocationToLobbyAsync(lobby.Id, allocation.AllocationId.ToString(), ct);

                ct.ThrowIfCancellationRequested();
                return lobby;
            }
            catch (Exception ex)
            {
                // Leave the lobby we joined or we stay a ghost in it; fire-and-forget so the error surfaces now.
                if (lobby != null)
                    RemoveSelfQuietlyAsync(lobby.Id).Forget();

                if (ex is not OperationCanceledException)
                    Debug.LogException(ex);
                throw;
            }
            finally
            {
                _gate.Release();
            }
        }

        private void ApplyWorldSeedFromLobby(Lobby lobby)
        {
            if (lobby.Data != null
                && lobby.Data.TryGetValue(Keys.WorldSeed, out DataObject seedObj)
                && SeedGenerator.TryParse(seedObj.Value, out ulong seed))
            {
                _worldSeed.Value.SetSeed(seed);
                return;
            }

            // Old host build without a seed: our world will diverge. Loud but not fatal.
            Debug.LogError($"[{nameof(LobbyGenerator)}] Lobby {lobby.Id} has no '{Keys.WorldSeed}' — procedural world will NOT match the host.");
        }

        private static bool HasRelayJoinCode(Lobby lobby)
            => lobby.Data != null
               && lobby.Data.TryGetValue(Keys.RelayJoinCode, out var code)
               && !string.IsNullOrWhiteSpace(code.Value);

        /// <summary>
        /// Awaits a resource-creating request with cancellation. If cancelled first, the late result
        /// is released in the background (lobby deleted or left).
        /// </summary>
        private static async UniTask<Lobby> AwaitOrReleaseLateAsync(Task<Lobby> request, bool asHost, CancellationToken ct)
        {
            try
            {
                return await request.AsUniTask().AttachExternalCancellation(ct);
            }
            catch (OperationCanceledException)
            {
                ReleaseLateLobbyAsync(request, asHost).Forget();
                throw;
            }
        }

        private static async UniTaskVoid ReleaseLateLobbyAsync(Task<Lobby> request, bool asHost)
        {
            Lobby late;
            try { late = await request; }
            catch { return; } // Request failed itself; nothing to release.

            if (late == null) return;
            Debug.LogWarning($"[{nameof(LobbyGenerator)}] Lobby request finished after cancellation — releasing {late.Id}.");
            if (asHost)
                await DeleteLobbyQuietlyAsync(late.Id);
            else
                await RemoveSelfQuietlyAsync(late.Id);
        }

        private static async UniTask DeleteLobbyQuietlyAsync(string lobbyId)
        {
            using var cts = CTSExtensions.CreateTimeoutCts(CLEANUP_TIMEOUT);
            try
            {
                await LobbyService.Instance.DeleteLobbyAsync(lobbyId).AsUniTask().AttachExternalCancellation(cts.Token);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[{nameof(LobbyGenerator)}] Cleanup: failed to delete lobby {lobbyId}: {ex.Message}");
            }
        }

        private static async UniTask RemoveSelfQuietlyAsync(string lobbyId)
        {
            using var cts = CTSExtensions.CreateTimeoutCts(CLEANUP_TIMEOUT);
            try
            {
                await LobbyService.Instance.RemovePlayerAsync(lobbyId, AuthenticationService.Instance.PlayerId)
                    .AsUniTask().AttachExternalCancellation(cts.Token);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[{nameof(LobbyGenerator)}] Cleanup: failed to leave lobby {lobbyId}: {ex.Message}");
            }
        }

        /// <summary>
        /// Binds the client's Relay allocation to its lobby entry so Lobby removes the player when
        /// the Relay connection drops (critical on web, where closing the tab skips LeaveLobby).
        /// Done only after a successful connect: retries call Shutdown() between attempts, which
        /// would get the player kicked mid-connect. Best-effort: failure only loses auto-cleanup.
        /// </summary>
        private static async UniTask BindClientAllocationToLobbyAsync(string lobbyId, string allocationId, CancellationToken ct)
        {
            try
            {
                await LobbyService.Instance.UpdatePlayerAsync(lobbyId, AuthenticationService.Instance.PlayerId,
                    new UpdatePlayerOptions { AllocationId = allocationId }).AsUniTask().AttachExternalCancellation(ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[{nameof(LobbyGenerator)}] Failed to bind Relay allocation to lobby player (auto-cleanup on disconnect disabled): {ex.Message}");
            }
        }

        /// <summary>Builds a Player object with nickname and ready-state. Pass allocationId only for host.</summary>
        private static Player BuildLocalPlayer(string nickname, string allocationId = null)
            => new Player(
                id: AuthenticationService.Instance.PlayerId,
                allocationId: allocationId,
                data: new Dictionary<string, PlayerDataObject>
                {
                    { Keys.Nickname, new PlayerDataObject(PlayerDataObject.VisibilityOptions.Member, nickname) },
                    { Keys.IsReady,    new PlayerDataObject(PlayerDataObject.VisibilityOptions.Member, Keys.False) },
                    { Keys.BestMeters,     new PlayerDataObject(PlayerDataObject.VisibilityOptions.Member, LocalBestMeters().ToString(System.Globalization.CultureInfo.InvariantCulture)) },
                    { Keys.HairColor,  new PlayerDataObject(PlayerDataObject.VisibilityOptions.Member, LocalHairColor().ToString(System.Globalization.CultureInfo.InvariantCulture)) }
                });

        // Read at join time, from the sealed local/account statistics. A missing service publishes 0.
        private static int LocalBestMeters() =>
            ServiceLocator.TryResolve(out IPlayerStatsService stats) ? stats.Current.PublicBestMeters : 0;

        private static int LocalHairColor() =>
            ServiceLocator.TryResolve(out IPlayerLocalProfile profile) ? profile.HairColor : 0;

        private async UniTaskVoid HeartbeatLoopAsync(string lobbyId, float interval, CancellationToken token)
        {
            var delay = TimeSpan.FromSeconds(interval);
            try
            {
                while (!token.IsCancellationRequested)
                {
                    // Wait first: lobby creation already counts as the first ping.
                    await UniTask.Delay(delay, DelayType.Realtime, PlayerLoopTiming.Update, token);
                    try
                    {
                        await LobbyService.Instance.SendHeartbeatPingAsync(lobbyId).AsUniTask().AttachExternalCancellation(token);
                        if (_enableHeartbeatLog)
                        {
                            Debug.Log("[LobbyGenerator] Ping");
                        }
                    }
                    catch (LobbyServiceException e) when (IsLobbyGone(e))
                    {
                        Debug.LogWarning($"[LobbyGenerator] Heartbeat stopped: lobby {lobbyId} is gone ({e.Reason}).");
                        return;
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        Debug.LogWarning($"[LobbyGenerator] Heartbeat Failed: {e.Message}");
                    }
                }
            }
            catch (OperationCanceledException) { }
        }

        /// <summary>
        /// Network failures and 5xx/429 are retried in the same region; anything else (quota, bad
        /// region, auth) moves to the next region or bubbles up.
        /// </summary>
        private static bool IsTransientRelayError(RelayServiceException ex)
            => ex.Reason is RelayExceptionReason.NetworkError
                         or RelayExceptionReason.RequestTimeOut
                         or RelayExceptionReason.RateLimited
                         or RelayExceptionReason.GatewayTimeout
                         or RelayExceptionReason.ServiceUnavailable
                         or RelayExceptionReason.InternalServerError
                         or RelayExceptionReason.BadGateway;

        /// <summary>Returns true for exceptions that mean the lobby no longer exists — safe to swallow.</summary>
        private static bool IsLobbyGone(LobbyServiceException ex)
            => ex.Reason is LobbyExceptionReason.LobbyNotFound
                        or LobbyExceptionReason.Forbidden
                        or LobbyExceptionReason.EntityNotFound;
    }
}
