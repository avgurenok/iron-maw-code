using Unity.Services.Lobbies.Models;
using UnityEngine;

namespace Avgurenok.API
{
    internal interface ILobbyEventInterpreter : ILobbyEventsService, IService
    {
        /// <summary>
        /// Sets the initial lobby state without raising any events. Call once before the first <see cref="ApplyChanges"/>.
        /// </summary>
        public void Setup(Lobby lobby);

        /// <summary>
        /// Diffs the new lobby state against the snapshot and raises the matching events.
        /// If no snapshot exists yet, stores the state without raising events.
        /// </summary>
        public void ApplyChanges(Lobby newLobby);

        /// <summary>
        /// Called by <see cref="LobbyUpdateService"/> on the SDK KickedFromLobby callback. Immediately raises
        /// <see cref="OnIWasKicked"/> with the last known lobby state. Must be called BEFORE the service stops.
        /// </summary>
        public void NotifyKicked();

        /// <summary>
        /// Called by <see cref="LobbyUpdateService"/> on the SDK LobbyDeleted callback. Immediately raises
        /// <see cref="OnLobbyDestroyed"/> with the last known lobby state. Must be called BEFORE the service stops.
        /// </summary>
        public void NotifyLobbyDestroyed();

        /// <summary>
        /// Forgets the lobby entirely (CurrentActualLobby = null, snapshot cleared). Called when leaving the session,
        /// otherwise a stale lobby would read as current.
        /// </summary>
        public void Reset();
    }
}