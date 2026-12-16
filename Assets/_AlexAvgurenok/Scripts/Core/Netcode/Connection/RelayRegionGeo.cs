using Unity.Scripting.LifecycleManagement;
using System;
using System.Collections.Generic;

namespace Avgurenok.Core
{
    /// <summary>
    /// Rough round trip between two Relay regions from their datacenter coordinates, for when QoS has no
    /// answer (web player, UDP blocked). Good enough to sort crews into good / fair / poor, nothing finer.
    /// </summary>
    internal static class RelayRegionGeo
    {
        private const double EarthRadiusKm = 6371.0;
        // Fiber is ~200 km/ms one way (100 km per ms of round trip); real routes are about twice as long.
        private const double KmPerRttMs = 50.0;
        private const int BaseRttMs = 15;

        [NoAutoStaticsCleanup]
        private static readonly Dictionary<string, (double Lat, double Lon)> Sites = new()
        {
            { "us-central1", (41.3, -95.9) },
            { "us-east1", (33.2, -80.0) },
            { "us-east4", (39.0, -77.5) },
            { "us-west1", (45.6, -121.2) },
            { "us-west2", (34.1, -118.2) },
            { "northamerica-northeast1", (45.5, -73.6) },
            { "southamerica-east1", (-23.5, -46.6) },
            { "europe-west1", (50.4, 3.8) },
            { "europe-west2", (51.5, -0.1) },
            { "europe-west3", (50.1, 8.7) },
            { "europe-west4", (53.4, 6.8) },
            { "europe-north1", (60.6, 27.0) },
            { "europe-central2", (52.2, 21.0) },
            { "me-west1", (32.1, 34.8) },
            { "asia-south1", (19.1, 72.9) },
            { "asia-southeast1", (1.35, 103.8) },
            { "asia-east1", (24.0, 120.9) },
            { "asia-northeast1", (35.7, 139.7) },
            { "asia-northeast3", (37.6, 127.0) },
            { "australia-southeast1", (-33.9, 151.2) },
        };

        /// <summary>False when either region is not in the table (renamed or new region).</summary>
        internal static bool TryEstimateRtt(string from, string to, out int rttMs)
        {
            rttMs = 0;
            if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to)) return false;
            if (!Sites.TryGetValue(from, out var a) || !Sites.TryGetValue(to, out var b)) return false;
            rttMs = BaseRttMs + (int)(DistanceKm(a, b) / KmPerRttMs);
            return true;
        }

        private static double DistanceKm((double Lat, double Lon) a, (double Lat, double Lon) b)
        {
            double dLat = ToRad(b.Lat - a.Lat);
            double dLon = ToRad(b.Lon - a.Lon);
            double h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                       + Math.Cos(ToRad(a.Lat)) * Math.Cos(ToRad(b.Lat)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
            return 2 * EarthRadiusKm * Math.Asin(Math.Min(1.0, Math.Sqrt(h)));
        }

        private static double ToRad(double degrees) => degrees * Math.PI / 180.0;
    }
}
