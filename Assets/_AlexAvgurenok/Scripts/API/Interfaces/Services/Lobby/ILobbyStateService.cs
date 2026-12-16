using Cysharp.Threading.Tasks;
using System.Threading;
using System.Threading.Tasks;
using Unity.Services.Lobbies.Models;

namespace Avgurenok.API
{
    internal interface ILobbyStateService : IService
    {
        UniTask SetReadyAsync (string lobbyId, string playerId, bool isReady, CancellationToken ct = default);
        bool IsPlayerReady (Lobby lobby, string playerId);
        bool AreAllPlayersReady (Lobby lobby);
    }
}