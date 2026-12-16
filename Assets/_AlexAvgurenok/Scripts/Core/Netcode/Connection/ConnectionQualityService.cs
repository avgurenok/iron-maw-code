using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using Unity.Services.Lobbies.Models;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// Player → Relay region → host round trip. The player's leg is QoS when measured, else a geographic
    /// guess from the nearest known region; the host's leg is what the host published on create.
    /// </summary>
    internal class ConnectionQualityService : IConnectionQualityService
    {
        // Total round trip through Relay. Past ~180 ms grabs, hits and doors start to feel late.
        private const int GoodRttMs = 100;
        private const int FairRttMs = 180;
        // A host that published nothing (web host, no QoS) is assumed to sit close to its region.
        private const int UnknownHostLegMs = 40;

        public async UniTask WarmUpAsync(CancellationToken ct = default)
        {
            try
            {
                await RelayRegionSelector.EnsureMeasuredAsync(ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[{nameof(ConnectionQualityService)}] Warm-up failed, ratings fall back to geography: {ex.Message}");
            }
        }

        public int EstimateRttMs(Lobby lobby)
        {
            string region = LobbyFacts.GetData(lobby, Keys.RelayRegion);
            if (string.IsNullOrEmpty(region)) return int.MaxValue;

            if (!RelayRegionSelector.TryGetMeasuredRtt(region, out int playerLeg)
                && !RelayRegionGeo.TryEstimateRtt(RelayRegionSelector.NearestRegionGuess(), region, out playerLeg))
                return int.MaxValue;

            int hostLeg = int.TryParse(LobbyFacts.GetData(lobby, Keys.HostRelayRttMs), out int published) && published > 0
                ? published
                : UnknownHostLegMs;
            return playerLeg + hostLeg;
        }

        public ConnectionQuality Rate(Lobby lobby)
        {
            int rtt = EstimateRttMs(lobby);
            if (rtt == int.MaxValue) return ConnectionQuality.Unknown;
            if (rtt <= GoodRttMs) return ConnectionQuality.Good;
            return rtt <= FairRttMs ? ConnectionQuality.Fair : ConnectionQuality.Poor;
        }
    }
}
