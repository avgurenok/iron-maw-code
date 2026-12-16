using System.Threading;
using Cysharp.Threading.Tasks;

namespace Avgurenok.API
{
    /// <summary>
    /// Host-side transport-layer admin operations (Relay / Netcode).
    /// </summary>
    internal interface IRelayAdminService : IService
    {
        /// <summary>
        /// Forcibly disconnects the Netcode client that corresponds to the given
        /// Lobby <paramref name="playerId"/>.
        /// </summary>
        /// <returns>
        /// <c>true</c> if a client was found and disconnected; <c>false</c> if already gone.
        /// </returns>
        UniTask<bool> DisconnectClientAsync(
            string playerId,
            string reason = null,
            CancellationToken cancellationToken = default);

        /// <summary>Disconnects every connected client except the host itself.</summary>
        UniTask DisconnectAllClientsAsync(
            string reason = null,
            CancellationToken cancellationToken = default);
    }
}