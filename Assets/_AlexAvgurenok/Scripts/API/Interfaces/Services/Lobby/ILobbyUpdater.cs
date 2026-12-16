using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Unity.Services.Lobbies;
using Unity.Services.Lobbies.Models;

namespace Avgurenok.API
{
    public interface ILobbyUpdater
    {
        /// <summary>
        /// Raised when the service failed to fetch lobby data (network down, lobby closed, rate limit, etc.).
        /// The subscriber decides what to do: show UI, leave the lobby, etc.
        /// </summary>
        event Action<LobbyServiceException> OnFetchFailed;

        /// <summary>
        /// Raised when the LobbyEvents subscription was lost and all resubscribe attempts are exhausted.
        /// </summary>
        event Action OnSubscriptionLost;

        event Action<Lobby> AfterSuccessfullUpdate;

        /// <summary>
        /// Starts the service: fetches the current lobby state and initializes the interpreter, subscribes to
        /// LobbyEvents, and starts the background polling loop. Call once after joining a lobby.
        /// </summary>
        UniTask StartAsync(CancellationToken externalCt = default);

        /// <summary>Stops the service and unsubscribes from all events. Safe to call multiple times.</summary>
        void Stop();

        /// <summary>
        /// Requests an immediate lobby refresh outside the polling schedule. Safe to call from UI.
        /// Returns <c>false</c> if skipped: the service is stopped/disposed, another request is in flight, or the
        /// cooldown (<see cref="ManualCooldownSeconds"/>) has not elapsed.
        /// </summary>
        bool RequestLobbyRefresh();
    }
}
