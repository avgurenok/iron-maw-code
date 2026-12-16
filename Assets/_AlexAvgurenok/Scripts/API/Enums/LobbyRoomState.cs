using System;

namespace Avgurenok.API
{
    [Obsolete]
    public enum LobbyRoomState
    {
        OutOfLobby,
        InLobby,
        Starting,
        InGame,
        Error
    }
}