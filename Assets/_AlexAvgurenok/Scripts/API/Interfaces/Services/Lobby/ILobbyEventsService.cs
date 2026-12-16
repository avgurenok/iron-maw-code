using System;
using Unity.Services.Lobbies.Models;

namespace Avgurenok.API
{
    public interface ILobbyEventsService : IService
    {
        Lobby CurrentActualLobby { get; }

        event Action<Lobby, Player> OnPlayerJoined;
        /// <summary>Raised when a player leaves the lobby. The string is the player Id.</summary>
        event Action<Lobby, string> OnPlayerLeft;
        /// <summary>Raised when a player's readinessKey value changes.</summary>
        event Action<Lobby, Player, bool> OnPlayerReadyChanged;
        /// <summary>Raised on any change to a player's data (including readiness).</summary>
        event Action<Lobby, Player> OnPlayerDataChanged;
        event Action<Lobby, string> OnHostChanged;
        /// <summary>
        /// Raised when a lobby key is added, changed or removed. A null DataObject means the key was removed.
        /// </summary>
        event Action<Lobby, string, DataObject> OnLobbyDataChanged;

        /// <summary>
        /// Raised when the local player was kicked. Guaranteed via the SDK KickedFromLobby callback before the service
        /// stops, unlike OnPlayerLeft, which needs a successful GetLobby after the kick. Lobby is the last known state.
        /// </summary>
        event Action<Lobby> OnIWasKicked;

        /// <summary>
        /// Raised when the lobby was destroyed (host closed it or the server deleted it). Guaranteed via the SDK
        /// LobbyDeleted callback before the service stops, so all clients and the host get it immediately.
        /// Lobby is the last known state.
        /// </summary>
        event Action<Lobby> OnLobbyDestroyed;
    }
}