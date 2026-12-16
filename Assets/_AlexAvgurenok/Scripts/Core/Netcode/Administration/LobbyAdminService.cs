using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Unity.Services.Authentication;
using Unity.Services.Lobbies;
using Unity.Services.Lobbies.Models;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// Wraps Unity Lobby player-admin operations (remove, kick, promote, update data).
    /// All methods are safe to call even when the lobby no longer exists on the server.
    /// </summary>
    internal class LobbyAdminService : ILobbyAdminService, IDisposable
    {
        // Serializes admin operations so remove/promote/etc. never run concurrently.
        private readonly SemaphoreSlim _adminGate = new SemaphoreSlim(1, 1);
        private bool _disposed;

        /// <summary>Semantic alias for <see cref="RemovePlayerFromLobbyAsync"/> used by host-side kick logic.</summary>
        public UniTask KickPlayerFromLobbyAsync(
            Lobby lobby,
            string playerId,
            CancellationToken cancellationToken = default)
        {
            NetcodeGuard.ThrowIfNotServer();
            return RemovePlayerFromLobbyAsync(lobby, playerId, cancellationToken);
        }

        public UniTask KickMyselfFromLobbyAsync(
            Lobby lobby, CancellationToken cancellationToken = default)
        {
            string playerId = AuthenticationService.Instance.PlayerId;
            return RemovePlayerFromLobbyAsync(lobby, playerId, cancellationToken);
        }

        /// <summary>
        /// Removes <paramref name="playerId"/> from the lobby.
        /// Silently succeeds if the lobby no longer exists (404 / LobbyNotFound).
        /// </summary>
        private async UniTask RemovePlayerFromLobbyAsync(
            Lobby lobby,
            string playerId,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            NetcodeGuard.ThrowIfPlayerIsNotInLobby(lobby, playerId);
            ValidateArgs(lobby.Id, nameof(lobby.Id));
            ValidateArgs(playerId, nameof(playerId));

            await _adminGate.WaitAsync(cancellationToken);
            try
            {
                await LobbyService.Instance.RemovePlayerAsync(lobby.Id, playerId)
                    .AsUniTask().AttachExternalCancellation(cancellationToken);
            }
            catch (LobbyServiceException ex) when (IsLobbyGone(ex))
            {
                // Lobby is already gone; nothing to leave.
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[LobbyAdminService] RemovePlayerAsync failed: {ex}");
                throw;
            }
            finally
            {
                await UniTask.SwitchToMainThread();
                _adminGate.Release();
            }
        }

        /// <summary>
        /// Transfers host rights to <paramref name="newHostPlayerId"/>.
        /// Silently succeeds if the lobby is already gone.
        /// </summary>
        public async UniTask PromoteToHostLobbyAsync(
            Lobby lobby,
            string newHostPlayerId,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            NetcodeGuard.ThrowIfNotServer();
            NetcodeGuard.ThrowIfPlayerIsNotInLobby(lobby, newHostPlayerId);
                
            ValidateArgs(lobby.Id, nameof(lobby.Id));
            ValidateArgs(newHostPlayerId, nameof(newHostPlayerId));

            await _adminGate.WaitAsync(cancellationToken);
            try
            {
                var options = new UpdateLobbyOptions { HostId = newHostPlayerId };
                await LobbyService.Instance.UpdateLobbyAsync(lobby.Id, options)
                    .AsUniTask().AttachExternalCancellation(cancellationToken);
            }
            catch (LobbyServiceException ex) when (IsLobbyGone(ex))
            {
                // Lobby already deleted; nothing to promote.
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[LobbyAdminService] PromoteToHostAsync failed: {ex}");
                throw;
            }
            finally
            {
                await UniTask.SwitchToMainThread();
                _adminGate.Release();
            }
        }

        /// <summary>
        /// Updates per-player data (e.g. nickname, ready-state).
        /// Returns <c>null</c> if the lobby is no longer available instead of throwing.
        /// </summary>
        public async UniTask<Lobby> UpdateLobbyPlayerDataAsync(
            Lobby lobby,
            string playerId,
            Dictionary<string, PlayerDataObject> playerData,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            NetcodeGuard.ThrowIfNotServer();
            ValidateArgs(lobby.Id, nameof(lobby.Id));
            ValidateArgs(playerId, nameof(playerId));
            if (playerData == null) throw new ArgumentNullException(nameof(playerData));

            await _adminGate.WaitAsync(cancellationToken);
            try
            {
                var options = new UpdatePlayerOptions { Data = playerData };
                return await LobbyService.Instance
                    .UpdatePlayerAsync(lobby.Id, playerId, options)
                    .AsUniTask().AttachExternalCancellation(cancellationToken);
            }
            catch (LobbyServiceException ex) when (IsLobbyGone(ex))
            {
                // Lobby vanished mid-update; callers must handle null.
                return null;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[LobbyAdminService] UpdatePlayerDataAsync failed: {ex}");
                throw;
            }
            finally
            {
                await UniTask.SwitchToMainThread();
                _adminGate.Release();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _adminGate.Dispose();
        }

        /// <summary>
        /// Returns true when the <see cref="LobbyServiceException"/> means the lobby
        /// no longer exists on the server and the operation can be silently skipped.
        /// </summary>
        private static bool IsLobbyGone(LobbyServiceException ex)
            => ex.Reason is LobbyExceptionReason.LobbyNotFound
                         or LobbyExceptionReason.EntityNotFound
                         or LobbyExceptionReason.Forbidden;

        private static void ValidateArgs(string value, string paramName)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentNullException(paramName);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(LobbyAdminService));
        }
    }
}