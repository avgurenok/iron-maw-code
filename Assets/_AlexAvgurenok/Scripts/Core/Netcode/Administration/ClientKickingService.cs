using System;
using System.Threading;
using System.Threading.Tasks;
using Avgurenok.API;
using Cysharp.Threading.Tasks;
using Unity.Services.Lobbies.Models;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// Orchestrates a complete player kick: first severs the Relay/Netcode connection,
    /// then removes the player from the Unity Lobby.
    ///
    /// Order matters:
    ///   1. <see cref="IRelayAdminService.DisconnectClientAsync"/> — transport layer.
    ///      Must come first so the kicked player cannot receive lobby-state updates
    ///      after removal starts.
    ///   2. <see cref="ILobbyAdminService.KickPlayerFromLobbyAsync"/> — cloud layer.
    ///
    /// If the Relay disconnect fails (client already gone) the lobby removal still runs,
    /// and vice-versa, so partial failures are handled gracefully.
    /// </summary>
    internal sealed class ClientKickingService : IClientKickingService, IInitializable
    {
        private readonly IRelayAdminService _relayAdmin;
        private readonly ILobbyAdminService _lobbyAdmin;
        private readonly Lazy<ILobbyReadService> _lobbyReadService = new Lazy<ILobbyReadService>(() => ServiceLocator.Resolve<ILobbyReadService>());
        private IPlayerRegistry _playerRegistry;
        private Lobby _lobby => _lobbyReadService.Value.CurrentActualLobby;
        public bool IsInitialized { get; private set; } = false;

        internal ClientKickingService(
            IRelayAdminService relayAdmin,
            ILobbyAdminService lobbyAdmin)
        {
            _relayAdmin = relayAdmin ?? throw new ArgumentNullException(nameof(relayAdmin));
            _lobbyAdmin = lobbyAdmin ?? throw new ArgumentNullException(nameof(lobbyAdmin));
        }

        public void Initialize()
        {
            _playerRegistry = ServiceLocator.Resolve<IPlayerRegistry>();
        }

        /// <summary>
        /// Fully kicks <paramref name="playerId"/> from both the Relay transport and the Lobby.
        /// </summary>
        /// <param name="lobby">Unity Lobby instance.</param>
        /// <param name="playerId">Unity Lobby player id (string GUID).</param>
        /// <param name="reason">
        /// Disconnect reason forwarded to the kicked client via Netcode.
        /// Shown to the player if your client-side disconnect handler surfaces it.
        /// </param>
        /// <param name="cancellationToken">Propagated to both underlying calls.</param>
        public async UniTask Server_KickPlayerAsync(
            string playerId,
            string reason = KickReasons.ByHost,
            CancellationToken cancellationToken = default)
        {
            var lobby = _lobby;
            if (lobby == null || string.IsNullOrWhiteSpace(lobby.Id)) throw new InvalidOperationException("[ClientKickingService] Not in a lobby.");
            if (string.IsNullOrWhiteSpace(playerId)) throw new ArgumentNullException(nameof(playerId));

            NetcodeGuard.ThrowIfNotServer();

            // Step 1: transport disconnect.
            bool disconnected = false;
            try
            {
                disconnected = await _relayAdmin.DisconnectClientAsync(playerId, reason, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                Debug.Log("[ClientKickingService] Operation cancelled.");
                return;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ClientKickingService] Relay disconnect failed for '{playerId}': {ex.Message}");
            }

            Debug.Log($"[ClientKickingService] Relay disconnect for '{playerId}': {(disconnected ? "OK" : "already gone")}");

            // Step 2: lobby removal.
            try
            {
                await _lobbyAdmin.KickPlayerFromLobbyAsync(lobby, playerId, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                Debug.Log("[ClientKickingService] Operation cancelled.");
                return;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ClientKickingService] Lobby kick failed for '{playerId}': {ex.Message}");
                throw;
            }

            Debug.Log($"[ClientKickingService] Player '{playerId}' fully kicked from lobby '{lobby.Id}'.");
        }

        /// <summary>
        /// Overload that accepts a Netcode <paramref name="clientId"/> (ulong) instead of a
        /// Unity Lobby player id. The lobby and player id are resolved automatically via
        /// <see cref="IPlayerResolverService"/>.
        /// </summary>
        /// <param name="clientId">Netcode / Relay client id (ulong).</param>
        /// <param name="reason">
        /// Disconnect reason forwarded to the kicked client via Netcode.
        /// </param>
        /// <param name="cancellationToken">Propagated to both underlying calls.</param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the <paramref name="clientId"/> cannot be mapped to a lobby player,
        /// e.g. when the player has already left or the lobby data is stale.
        /// </exception>
        public async UniTask Server_KickPlayerAsync(
            ulong clientId,
            string reason = KickReasons.ByHost,
            CancellationToken cancellationToken = default)
        {
            NetcodeGuard.ThrowIfNotServer();

            using (var cts = CTSExtensions.CreateTimeoutCts(TimeSpan.FromSeconds(10), cancellationToken))
                await UniTask.WaitUntil(() => _playerRegistry != null && _playerRegistry.IsActive,
                    PlayerLoopTiming.Update, cts.Token);

            if (!_playerRegistry.TryResolve(clientId, out var playerInfo))
                throw new InvalidOperationException(
                    $"[ClientKickingService] Cannot resolve clientId '{clientId}' to a lobby player. " +
                    "The player may have already left or lobby data is stale.");

            await Server_KickPlayerAsync(playerInfo.LobbyPlayerId.ToString(), reason, cancellationToken);
        }
    }
}