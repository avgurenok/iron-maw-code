using System;
using System.Collections.Generic;
using Unity.Services.Lobbies.Models;

namespace Avgurenok.API
{
    /// <summary>Lifecycle of the LobbyManager network session (lobby + NGO).</summary>
    public enum LobbySessionState
    {
        /// <summary>No lobby, no NGO.</summary>
        Idle,
        /// <summary>Creating/joining (Auth -> Relay -> NGO -> Lobby). Cancelled by leaving.</summary>
        Connecting,
        /// <summary>Session is up: in the lobby, NGO connected.</summary>
        InLobby,
        /// <summary>Leaving and tearing down the session.</summary>
        Leaving,
    }

    public interface ILobbyReadService : IService
    {
        event Action<Lobby> OnLobbyCreated;
        event Action<Lobby> OnLobbyJoined;
        event Action<string> OnUnexpectedProblem;
        event Action<Exception> OnException;
        event Action<List<Lobby>> OnLobbyListRefreshed;

        event Action OnResetForNewSessionWhenLeavingLobby;

        LobbySessionState SessionState { get; }
        Lobby CurrentActualLobby { get; }
        string NetcodeNickname { get; }
        string AuthenticatorPlayerId { get; }

        bool IsPlayerReady(Lobby lobby, string playerId);
        bool AreAllPlayersReady(Lobby lobby);

        double LastTimeLobbyListRefreshedSeconds { get; }
        System.Diagnostics.Stopwatch TimerFromLastLobbyListRefreshing { get; }
    }
}