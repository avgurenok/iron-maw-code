using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Unity.Services.Lobbies;
using Unity.Services.Lobbies.Models;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// Internal player-readiness updates and queries. Public callers use ILobbyReadService/ILobbyWriteService.
    /// </summary>
    internal class LobbyStateService : ILobbyStateService
    {
        // Main-thread only (SwitchToMainThread on entry), so plain fields need no locking.
        private bool _targetReady;
        private bool _isProcessing;

        private float _lastExecutionTime;
        private const float COOLDOWN = 2.5f;

        /// <summary>
        /// Sends readiness sequentially with a cooldown; calls during a send only update the target value.
        /// <paramref name="ct"/> is the session token, so the loop stops instead of updating a lobby already left.
        /// </summary>
        public async UniTask SetReadyAsync (string lobbyId, string playerId, bool isReady, CancellationToken ct = default)
        {
            await UniTask.SwitchToMainThread(ct);

            _targetReady = isReady;
            if (_isProcessing)
                return;
            _isProcessing = true;

            try
            {
                while (true) // Loops in case the target changed during the cooldown or send.
                {
                    float delay = COOLDOWN - (Time.realtimeSinceStartup - _lastExecutionTime);
                    if (delay > 0)
                        await UniTask.Delay(TimeSpan.FromSeconds(delay), DelayType.Realtime, PlayerLoopTiming.Update, ct);

                    bool valueToSend = _targetReady;
                    _lastExecutionTime = Time.realtimeSinceStartup;

                    await SetReadyPrivateOnly(lobbyId, playerId, valueToSend, ct);

                    if (valueToSend == _targetReady)
                        return;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"Error updating player ready state: {ex}");
                throw;
            }
            finally
            {
                _isProcessing = false;
            }
        }

        public bool IsPlayerReady(Lobby lobby, string playerId)
        {
            var player = lobby.Players.FirstOrDefault(p => p.Id == playerId);
            if (player == null)
                return false;

            if (!player.Data.TryGetValue(Keys.IsReady, out var readyData))
                return false;

            return ParseBoolSafe(readyData.Value);
        }

        public bool AreAllPlayersReady(Lobby lobby)
        {
            if (lobby.Players == null || lobby.Players.Count == 0)
                return false;

            return lobby.Players.All(p =>
            {
                if (!p.Data.TryGetValue(Keys.IsReady, out var readyData))
                    return false;

                return ParseBoolSafe(readyData.Value);
            });
        }

        private async UniTask SetReadyPrivateOnly(string lobbyId, string playerId, bool isReady, CancellationToken ct)
        {
            var data = new Dictionary<string, PlayerDataObject>
            {
                {
                    Keys.IsReady,
                    new PlayerDataObject(
                    visibility: PlayerDataObject.VisibilityOptions.Member,
                    value: isReady.ToString()
                )}
            };

            var options = new UpdatePlayerOptions
            {
                Data = data
            };

            await LobbyService.Instance.UpdatePlayerAsync(lobbyId, playerId, options).AsUniTask().AttachExternalCancellation(ct);
        }

        private bool ParseBoolSafe(string value)
        {
            return bool.TryParse(value, out var result) && result;
        }
    }
}
