using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using Unity.Services.Lobbies.Models;

namespace Avgurenok.API
{
    internal interface ILobbyGenerator : IService
    {
        // On error or cancellation, Create/Join clean up their cloud resources (a created lobby is deleted, a joined
        // lobby is left) and INetworkManagerStarter shuts the NetworkManager down. The caller only handles local state.
        UniTask<Lobby> CreateLobbyAndHostAsync(string lobbyName, int maxPlayers, string nickname, bool isPrivate, CancellationToken ct = default);
        UniTask<Lobby> CreatePasswordLobbyAndHostAsync(string lobbyName, int maxPlayers, string nickname, string password, CancellationToken ct = default);
        UniTask<Lobby> JoinLobbyByCodeAndConnectAsync(string lobbyCode, string nickname, CancellationToken ct = default);
        UniTask<Lobby> JoinLobbyByIdAndConnectAsync(string lobbyId, string nickname, CancellationToken ct = default);
        UniTask<Lobby> JoinPasswordLobbyByIdAndConnectAsync(string lobbyId, string nickname, string password, CancellationToken ct = default);
        /// <summary>Host deletes the lobby, client leaves it. "Lobby already gone" is not an error.</summary>
        UniTask LeaveLobbyAsync(Lobby lobby, CancellationToken ct = default);
        void StartHeartbeat(string lobbyId, float interval);
        void StopHeartbeat();
    }
}