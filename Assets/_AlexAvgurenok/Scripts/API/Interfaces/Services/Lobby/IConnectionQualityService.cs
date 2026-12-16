using Cysharp.Threading.Tasks;
using System.Threading;
using Unity.Services.Lobbies.Models;

namespace Avgurenok.API
{
    /// <summary>
    /// Estimates the round trip to a lobby host: player → host's Relay region → host. Desktop measures
    /// the player's leg with Relay QoS; without QoS (web, blocked UDP) both legs are guessed from geography.
    /// </summary>
    public interface IConnectionQualityService : IService
    {
        /// <summary>Measures (or reuses cached) latencies to the Relay regions. Never throws except on cancellation.</summary>
        UniTask WarmUpAsync(CancellationToken ct = default);

        /// <summary>Estimated round trip in ms; int.MaxValue when the lobby carries no region.</summary>
        int EstimateRttMs(Lobby lobby);

        ConnectionQuality Rate(Lobby lobby);
    }
}
