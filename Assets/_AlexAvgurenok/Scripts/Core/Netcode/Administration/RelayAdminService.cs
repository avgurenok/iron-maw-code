using System;
using System.Collections.Generic;
using System.Threading;
using Avgurenok.API;
using Cysharp.Threading.Tasks;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// Wraps Unity Netcode <see cref="NetworkManager"/> host-side disconnect operations.
    /// Responsible solely for the Relay/transport layer; lobby removal lives in
    /// <see cref="LobbyAdminService"/>.
    ///
    /// Usage pattern:
    ///   1. Call <see cref="DisconnectClientAsync"/> to sever the Netcode connection.
    ///   2. Separately call <see cref="LobbyAdminService.KickPlayerFromLobbyAsync"/>
    ///      (or use <see cref="PlayerKickFacade"/> which does both).
    /// </summary>
    internal sealed class RelayAdminService : IRelayAdminService
    {
        // Netcode ClientId → Unity Lobby playerId mapping maintained by the caller.
        // RelayAdminService itself has no dependency on the Lobby SDK.
        private readonly Lazy<PlayerRegistry> _playerRegistry = new(() => ServiceLocator.Resolve<PlayerRegistry>());

        /// <summary>
        /// Disconnects the Netcode client whose Lobby <paramref name="playerId"/> maps to a
        /// known <see cref="NetworkClient"/>. Must be called on the host.
        /// </summary>
        /// <param name="playerId">Unity Lobby player id (string GUID).</param>
        /// <param name="reason">
        /// Optional human-readable reason forwarded to the client before disconnect.
        /// Leave <c>null</c> to skip sending a reason message.
        /// </param>
        /// <returns>
        /// <c>true</c> if the client was found and disconnected;
        /// <c>false</c> if the client was already gone or the mapping was unknown.
        /// </returns>
        public UniTask<bool> DisconnectClientAsync(
            string playerId,
            string reason = null,
            CancellationToken cancellationToken = default)
        {
            NetcodeGuard.ThrowIfNotServer();

            if (string.IsNullOrWhiteSpace(playerId))
                throw new ArgumentNullException(nameof(playerId));

            // All NetworkManager calls must happen on the main thread.
            // UniTask.SwitchToMainThread is a no-op when already on main thread.
            return DisconnectOnMainThreadAsync(playerId, reason, cancellationToken);
        }

        /// <summary>
        /// Disconnects all currently connected clients (e.g., when shutting the session down).
        /// Does NOT shut down <see cref="NetworkManager"/> itself.
        /// </summary>
        public async UniTask DisconnectAllClientsAsync(
            string reason = null,
            CancellationToken cancellationToken = default)
        {
            NetcodeGuard.ThrowIfNotServer();

            await UniTask.SwitchToMainThread(cancellationToken);

            var nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsHost) return;

            // Snapshot the list — ConnectedClientsList mutates as we disconnect.
            var clientIds = new List<ulong>(nm.ConnectedClientsIds);

            foreach (var clientId in clientIds)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Skip the host's own id.
                if (clientId == nm.LocalClientId) continue;

                DisconnectSingleClient(nm, clientId, reason);
            }
        }

        private async UniTask<bool> DisconnectOnMainThreadAsync(
            string playerId,
            string reason,
            CancellationToken cancellationToken)
        {
            await UniTask.SwitchToMainThread(cancellationToken);

            var nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsHost)
            {
                Debug.LogWarning("[RelayAdminService] DisconnectClient called but NetworkManager is not hosting.");
                return false;
            }

            if (!_playerRegistry.Value.TryResolve(playerId, out var playerInfo))
            {
                Debug.LogWarning($"[RelayAdminService] No Netcode client id found for lobby player '{playerId}'. " +
                                 "Player may have already disconnected.");
                return false;
            }

            if (!nm.ConnectedClients.ContainsKey(playerInfo.ClientId))
            {
                Debug.Log($"[RelayAdminService] Client {playerInfo.ClientId} (lobby '{playerId}') is no longer connected.");
                return false;
            }

            DisconnectSingleClient(nm, playerInfo.ClientId, reason);
            return true;
        }

        /// <summary>Low-level call — caller must guarantee main thread + host state.</summary>
        private static void DisconnectSingleClient(NetworkManager nm, ulong clientId, string reason)
        {
            try
            {
                // NetworkManager.DisconnectClient sends a disconnect message to the client
                // and then removes it from the connected clients list.
                // The optional `reason` string is forwarded to the client's
                // OnClientDisconnectCallback so it can display a meaningful message.
                nm.DisconnectClient(clientId, reason);

                Debug.Log($"[RelayAdminService] Disconnected client {clientId}" +
                          (reason != null ? $" (reason: {reason})" : string.Empty));
            }
            catch (Exception ex)
            {
                // DisconnectClient can throw if the transport layer is already torn down.
                Debug.LogWarning($"[RelayAdminService] DisconnectClient({clientId}) threw: {ex}");
            }
        }
    }
}