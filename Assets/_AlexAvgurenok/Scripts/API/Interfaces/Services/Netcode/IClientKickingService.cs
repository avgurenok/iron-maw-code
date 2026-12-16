using Cysharp.Threading.Tasks;
using System.Threading;
using Unity.Services.Lobbies.Models;

namespace Avgurenok.API
{
    /// <summary>Netcode disconnect reasons the kicked client maps back to <see cref="SessionEndReason.Kicked"/>.</summary>
    public static class KickReasons
    {
        public const string ByHost = "You have been kicked by the host.";
    }

    internal interface IClientKickingService : IService
    {
        UniTask Server_KickPlayerAsync(
            string playerId,
            string reason = KickReasons.ByHost,
            CancellationToken cancellationToken = default);
        UniTask Server_KickPlayerAsync(
            ulong clientId,
            string reason = KickReasons.ByHost,
            CancellationToken cancellationToken = default);
    }
}
