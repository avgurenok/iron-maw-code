using Unity.Scripting.LifecycleManagement;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Unity.Services.Relay;
using UnityEngine;
using Avgurenok.API;

namespace Avgurenok.Core
{
    /// <summary>
    /// Relay region order for host allocation. Region is always explicit: without QoS (always the case on
    /// WebGL) Relay picks by request IP, which under a VPN is the exit node and can put the group overseas.
    /// Order: (1) region the host already bound this session; (2) desktop QoS results; (3) European
    /// fallback list (Relay redirects retired regions). Filtered by ListRegionsAsync when it answers;
    /// LobbyGenerator walks the list until the host gets BIND (see CreateLobbyAndHostCoreAsync).
    /// </summary>
    [NoAutoStaticsCleanup]
    internal static class RelayRegionSelector
    {
        /// <summary>
        /// Fallback order for a Europe/CIS audience: Warsaw and Finland are closest to Moscow,
        /// the Netherlands is the core European GCP region.
        /// </summary>
        private static readonly string[] FallbackRegions = { "europe-central2", "europe-north1", "europe-west4" };

        /// <summary>Max regions to try per lobby creation.</summary>
        internal const int MaxRegionsToTry = 3;

        private static readonly TimeSpan ListRegionsTimeout = TimeSpan.FromSeconds(5);
#if !UNITY_WEBGL
        private static readonly TimeSpan QosTimeout = TimeSpan.FromSeconds(6);
        private const string QosRelayServiceName = "relay";
#endif
        /// <summary>QoS and the region list are stable for minutes, so don't re-measure per lobby.</summary>
        private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(10);

        private static List<string> s_cachedOrder;
        private static float s_cachedAt = float.NegativeInfinity;
        private static string s_lastGoodRegion;
        // Every QoS answer of the last measurement, usable or not (crew list link ratings).
        private static Dictionary<string, int> s_measuredRttMs = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            s_cachedOrder = null;
            s_cachedAt = float.NegativeInfinity;
            s_lastGoodRegion = null;
            s_measuredRttMs = new Dictionary<string, int>();
        }

        /// <summary>For LogExporter: last working region and the cached order.</summary>
        internal static string DescribeState()
            => $"last good region: {s_lastGoodRegion ?? "-"}; cached order: {(s_cachedOrder == null ? "-" : string.Join(", ", s_cachedOrder))}";

        /// <summary>Measures once per CacheLifetime; later calls return at once. Never throws except on cancellation.</summary>
        internal static async UniTask EnsureMeasuredAsync(CancellationToken ct) => await GetCandidateRegionsAsync(ct);

        /// <summary>Round trip measured by QoS this cache period; false on web, under a UDP-blocking VPN or before a measurement.</summary>
        internal static bool TryGetMeasuredRtt(string region, out int rttMs)
        {
            rttMs = 0;
            return !string.IsNullOrEmpty(region) && s_measuredRttMs.TryGetValue(region, out rttMs);
        }

        /// <summary>Best guess of the region nearest to this player: best QoS answer, last bound region, then the fallback list.</summary>
        internal static string NearestRegionGuess()
        {
            string best = null;
            int bestRtt = int.MaxValue;
            foreach (var pair in s_measuredRttMs)
                if (pair.Value < bestRtt) { best = pair.Key; bestRtt = pair.Value; }
            return best ?? s_lastGoodRegion ?? FallbackRegions[0];
        }

        /// <summary>Host bound successfully; start with this region next time.</summary>
        internal static void ReportSuccess(string region) => s_lastGoodRegion = region;

        /// <summary>Region failed to BIND; demote it so we don't start with it again.</summary>
        internal static void ReportFailure(string region)
        {
            if (s_lastGoodRegion == region) s_lastGoodRegion = null;
            if (s_cachedOrder != null && s_cachedOrder.Remove(region))
                s_cachedOrder.Add(region); // moved to the end, not dropped: may be a one-off failure
        }

        /// <summary>Never throws except on cancellation; worst case returns the fallback list.</summary>
        internal static async UniTask<IReadOnlyList<string>> GetCandidateRegionsAsync(CancellationToken ct)
        {
            if (s_cachedOrder == null || Time.realtimeSinceStartup - s_cachedAt > CacheLifetime.TotalSeconds)
            {
                s_cachedOrder = await BuildOrderAsync(ct);
                s_cachedAt = Time.realtimeSinceStartup;
                Debug.Log($"[{nameof(RelayRegionSelector)}] Region order: {string.Join(", ", s_cachedOrder)}");
            }

            var result = new List<string>(s_cachedOrder);
            if (!string.IsNullOrEmpty(s_lastGoodRegion) && result.Remove(s_lastGoodRegion))
                result.Insert(0, s_lastGoodRegion);

            return result.Take(MaxRegionsToTry).ToList();
        }

        private static async UniTask<List<string>> BuildOrderAsync(CancellationToken ct)
        {
            HashSet<string> available = await TryListRegionsAsync(ct);

            var order = new List<string>();
#if !UNITY_WEBGL
            foreach (string region in await TryMeasureQosAsync(available, ct))
                AddIfAvailable(order, region, available);
#endif
            foreach (string region in FallbackRegions)
                AddIfAvailable(order, region, available);

            // No European region in the service list (renamed?): use whatever the service offers.
            if (order.Count == 0 && available != null)
                order.AddRange(available);
            if (order.Count == 0)
                order.AddRange(FallbackRegions);

            return order;
        }

        private static void AddIfAvailable(List<string> order, string region, HashSet<string> available)
        {
            if (string.IsNullOrEmpty(region) || order.Contains(region)) return;
            if (available != null && !available.Contains(region)) return;
            order.Add(region);
        }

        private static async UniTask<HashSet<string>> TryListRegionsAsync(CancellationToken ct)
        {
            using var cts = CTSExtensions.CreateTimeoutCts(ListRegionsTimeout, ct);
            try
            {
                var regions = await RelayService.Instance.ListRegionsAsync().AsUniTask().AttachExternalCancellation(cts.Token);
                var set = new HashSet<string>(regions.Select(r => r.Id).Where(id => !string.IsNullOrEmpty(id)));
                return set.Count > 0 ? set : null;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Debug.LogWarning($"[{nameof(RelayRegionSelector)}] ListRegions timed out — using the built-in region list.");
                return null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Debug.LogWarning($"[{nameof(RelayRegionSelector)}] ListRegions failed — using the built-in region list: {ex.Message}");
                return null;
            }
        }

#if !UNITY_WEBGL
        /// <summary>
        /// UDP pings to Relay QoS servers. Empty under a VPN that blocks UDP; the fallback list covers that.
        /// </summary>
        private static async UniTask<List<string>> TryMeasureQosAsync(HashSet<string> available, CancellationToken ct)
        {
            var qos = Unity.Services.Qos.QosService.Instance;
            if (qos == null) return new List<string>();

            using var cts = CTSExtensions.CreateTimeoutCts(QosTimeout, ct);
            try
            {
                var results = await qos
                    .GetSortedQosResultsAsync(QosRelayServiceName, available?.ToList())
                    .AsUniTask()
                    .AttachExternalCancellation(cts.Token);

                var measured = new Dictionary<string, int>();
                foreach (var r in results)
                    if (!string.IsNullOrEmpty(r.Region) && r.AverageLatencyMs > 0 && r.AverageLatencyMs < 5000)
                        measured[r.Region] = r.AverageLatencyMs;
                s_measuredRttMs = measured;

                // Drop unresponsive regions (int.MaxValue) and those with high packet loss.
                var usable = results
                    .Where(r => r.AverageLatencyMs > 0 && r.AverageLatencyMs < 1000 && r.PacketLossPercent < 0.5f)
                    .ToList();
                Debug.Log($"[{nameof(RelayRegionSelector)}] QoS: " +
                          string.Join(", ", usable.Select(r => $"{r.Region} {r.AverageLatencyMs}ms {r.PacketLossPercent:P0}")));
                return usable.Select(r => r.Region).ToList();
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Debug.LogWarning($"[{nameof(RelayRegionSelector)}] QoS timed out — falling back to the built-in region list.");
                return new List<string>();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Debug.LogWarning($"[{nameof(RelayRegionSelector)}] QoS failed — falling back to the built-in region list: {ex.Message}");
                return new List<string>();
            }
        }
#endif
    }
}
