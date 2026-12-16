using Cysharp.Threading.Tasks;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unity.Services.Lobbies.Models;

namespace Avgurenok.API
{
    internal interface ILobbyAdminService : IService
    {
        /// <summary>Removes yourself from the lobby (kick). Requires no rights.</summary>
        UniTask KickMyselfFromLobbyAsync(Lobby lobby, CancellationToken cancellationToken = default);

        /// <summary>Removes a player from the lobby (kick). Requires host/admin rights.</summary>
        UniTask KickPlayerFromLobbyAsync(Lobby lobby, string playerId, CancellationToken cancellationToken = default);

        /// <summary>Assigns a new host (HostId). Only the current lobby host can do this.</summary>
        UniTask PromoteToHostLobbyAsync(Lobby lobby, string newHostPlayerId, CancellationToken cancellationToken = default);

        /// <summary>Updates player data (adds/replaces fields). Requires rights.</summary>
        UniTask<Lobby> UpdateLobbyPlayerDataAsync(Lobby lobby, string playerId, Dictionary<string, PlayerDataObject> playerData, CancellationToken cancellationToken = default);
    }
}