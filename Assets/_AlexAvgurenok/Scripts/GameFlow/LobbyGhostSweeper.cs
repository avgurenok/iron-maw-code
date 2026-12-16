using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Unity.Netcode;
using Unity.Services.Lobbies.Models;
using UnityEngine;

namespace Avgurenok.GameFlow
{
    /// <summary>
    /// Host only: a member whose NGO connection is gone (closed tab, crash, lost network) but who is still listed in
    /// the lobby is removed from it after a short grace. Otherwise the Lobby service keeps the ghost until its Relay
    /// disconnect timeout (minutes), and the crew form shows a contributor who is not there. Members that never
    /// connected over NGO yet (still joining) are left alone.
    /// </summary>
    internal sealed class LobbyGhostSweeper : IDisposable
    {
        private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(2);
        private const float GraceSeconds = 4f;

        private readonly ILobbyReadService _lobbyRead;
        private readonly IAuthenticator _authenticator;
        private readonly IClientKickingService _kicking;
        private readonly CancellationTokenSource _cts = new();

        // Lobby player id -> NGO client id, learned while the member was connected.
        private readonly Dictionary<string, ulong> _connected = new();
        private readonly Dictionary<string, float> _missingSince = new();
        private readonly HashSet<string> _removing = new();
        private string _lobbyId;

        public LobbyGhostSweeper(ILobbyReadService lobbyRead, IAuthenticator authenticator, IClientKickingService kicking)
        {
            _lobbyRead = lobbyRead;
            _authenticator = authenticator;
            _kicking = kicking;
            WatchAsync(_cts.Token).Forget();
        }

        public void Dispose() => CTSExtensions.SafeCancel(_cts);

        private async UniTaskVoid WatchAsync(CancellationToken ct)
        {
            while (!await UniTask.Delay(CheckInterval, DelayType.Realtime, PlayerLoopTiming.Update, ct).SuppressCancellationThrow())
            {
                try
                {
                    Sweep();
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
            }
        }

        private void Sweep()
        {
            Lobby lobby = _lobbyRead.CurrentActualLobby;
            NetworkManager nm = NetworkManager.Singleton;
            bool hosting = lobby != null && _lobbyRead.SessionState == LobbySessionState.InLobby
                           && lobby.HostId == _authenticator.PlayerId && nm != null && nm.IsServer && nm.IsListening;
            if (!hosting || lobby.Id != _lobbyId)
            {
                _connected.Clear();
                _missingSince.Clear();
                _lobbyId = hosting ? lobby.Id : null;
                if (!hosting) return;
            }

            if (ServiceLocator.TryResolve(out IPlayerRegistry registry) && registry.AllPlayers != null)
                foreach (PlayerInfo info in registry.AllPlayers)
                {
                    string id = info.LobbyPlayerId.ToString();
                    if (!string.IsNullOrEmpty(id) && nm.ConnectedClientsIds.Contains(info.ClientId)) _connected[id] = info.ClientId;
                }

            float now = Time.realtimeSinceStartup;
            foreach (Player member in lobby.Players ?? Enumerable.Empty<Player>())
            {
                if (member?.Id == null || member.Id == lobby.HostId) continue;
                if (!_connected.TryGetValue(member.Id, out ulong clientId) || nm.ConnectedClientsIds.Contains(clientId))
                {
                    _missingSince.Remove(member.Id);
                    continue;
                }

                if (!_missingSince.TryGetValue(member.Id, out float since))
                {
                    _missingSince[member.Id] = now;
                    continue;
                }
                if (now - since >= GraceSeconds && _removing.Add(member.Id)) RemoveAsync(member.Id).Forget();
            }
        }

        private async UniTaskVoid RemoveAsync(string playerId)
        {
            try
            {
                Debug.Log($"[{nameof(LobbyGhostSweeper)}] Member {playerId} lost its connection: removing it from the crew.");
                await _kicking.Server_KickPlayerAsync(playerId, "Connection lost.", _cts.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                // Usually it left on its own between the check and the call.
                Debug.LogWarning($"[{nameof(LobbyGhostSweeper)}] Could not remove disconnected member {playerId}: {ex.Message}");
            }
            finally
            {
                _removing.Remove(playerId);
                _connected.Remove(playerId);
                _missingSince.Remove(playerId);
            }
        }
    }
}
