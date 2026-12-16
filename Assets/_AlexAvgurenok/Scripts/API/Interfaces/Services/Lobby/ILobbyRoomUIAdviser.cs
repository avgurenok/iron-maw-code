
using System;
using System.Collections.Generic;
using Unity.Services.Lobbies.Models;
using Unity.Services.Matchmaker.Models;

namespace Avgurenok.API
{
    public interface ILobbyRoomUIAdviser
    {
        IReadOnlyList<PlayerEntry> Players { get; }

        /// <summary>
        /// Current list of players in the lobby, with their ready status and other info. Emitted when lobby data changes (player joins/leaves, ready status changes, etc).
        /// The second parameter indicates the number of empty slots in the lobby.
        /// </summary>
        event Action<List<PlayerEntry>, int> OnPlayersChanged;
        event Action<bool> OnCanStartChanged;
        event Action<string, string, int, int> OnLobbyInfoChanged;
        /// <summary>Args: lobbyName, lobbyCode, currentPlayers, maxPlayers.</summary>
        event Action<string, string, int, int> OnLobbyCreated;
        /// <summary>The bool is start readiness.</summary>
        event Action<bool> IJoinedLobby;

        // Requests handled by the FlowCoordinator, which performs the network operations.
        event Action OnRequestStartGame;
        event Action<bool> OnRequestChangeReady;
        event Action OnRequestLeaveLobby;
        event Action<string> OnRequestKickPlayer; // playerId

        bool IsPlayerReady { get; }
        bool AreAllPlayersReady { get; }

        void SetReadyRequested(bool isReady);
        void StartGameRequested();
        void LeaveLobbyRequested();
        void KickPlayerRequested(string playerId);
    }
}
