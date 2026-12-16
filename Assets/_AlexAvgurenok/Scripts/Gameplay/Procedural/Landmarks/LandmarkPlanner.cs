using System.Collections.Generic;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>One planned point of interest; all positions are route space (XZ).</summary>
    public struct LandmarkSite
    {
        public LandmarkKind Kind;
        public LandmarkMarker Marker;
        public Vector2 Center;
        public float Radius;
        /// <summary>Degrees; the site frame's +Z points away from the track.</summary>
        public float Yaw;
        /// <summary>Nearest track centerline point: trails start here.</summary>
        public Vector2 TrackPoint;
    }

    /// <summary>
    /// Picks a leg's landmarks on the land side, deterministic per seed and leg, and reserves their clearings in the
    /// forest request (glade around the footprint, a cleared corridor along the trail).
    /// </summary>
    public static class LandmarkPlanner
    {
        private const int Attempts = 120;
        private const float TrailClearRadius = 2.5f;
        private const float TrailClearStep = 4f;

        public static List<LandmarkSite> Plan(LandmarkKitSO kit, ForestLegRequest request)
        {
            var sites = new List<LandmarkSite>();
            if (kit == null || request.LegIndex < kit.FirstLeg || request.Cells.Count == 0 || kit.Landmarks.Length == 0) return sites;

            DeterministicRNG rng = request.Rng.GetStream($"Landmark.{request.LegIndex}");
            // Route difficulty: the top of the count range is cut on later legs (the minimum stays), and landmarks
            // stand deeper in the forest.
            RouteDifficultySO difficulty = request.Difficulty;
            int max = Mathf.Max(kit.PerLeg.x, kit.PerLeg.y - (difficulty != null ? difficulty.LandmarkMaxCut(request.LegIndex) : 0));
            float extra = difficulty != null ? difficulty.LandmarkExtraDistance(request.LegIndex) : 0f;
            int wanted = rng.Range(kit.PerLeg.x, max + 1);
            // Directed: the first share must land in the explore window, the last stretch takes at most a few.
            int directed = Mathf.CeilToInt(wanted * kit.DirectedShare);
            int late = 0;
            var used = new HashSet<LandmarkKind>();
            for (int attempt = 0; attempt < Attempts && sites.Count < wanted; attempt++)
            {
                LandmarkEntry entry = PickEntry(kit, rng, used);
                Vector2Int cell = request.Cells[rng.Range(0, request.Cells.Count)];
                var p = new Vector2((cell.x + rng.Range(-0.5f, 0.5f)) * request.TileSize, (cell.y + rng.Range(0f, 1f)) * request.TileSize);
                if (!request.Track.TryNearest(p, 2, out TrackHit hit) || hit.Signed <= 0f) continue;

                float fromTrack = entry.Radius + rng.Range(kit.EdgeFromTrack.x, kit.EdgeFromTrack.y) + extra;
                Vector2 center = p - hit.TowardTrack * (fromTrack - hit.Distance);
                // Another stretch of track (a turn) must not be nearer than the one we measured from.
                if (!request.Track.TryNearest(center, 3, out TrackHit check) || check.Signed < fromTrack - 4f) continue;
                if (!OnLand(request, center, entry.Radius + kit.GladeMargin * 0.5f)) continue;
                if (NearStation(request, center, entry.Radius + kit.StationMargin)) continue;
                if (TooClose(sites, center, kit.Spacing)) continue;
                Vector2 trackPoint = center + check.TowardTrack * check.Distance;
                if (NearBlockage(request, trackPoint)) continue;
                // Leg pacing: crowd the middle of the leg, thin the last stretch (roll always drawn: stable sequence).
                float keepRoll = rng.NextFloat();
                if (request.LegProgressAt != null)
                {
                    float progress = request.LegProgressAt(trackPoint);
                    if (keepRoll >= kit.KeepAt(progress)) continue;
                    bool inWindow = progress >= kit.DirectedWindow.x && progress <= kit.DirectedWindow.y;
                    // The directed quota relaxes in the last third of the attempts, so a cramped leg still gets its count.
                    if (sites.Count < directed && !inWindow && attempt < Attempts * 2 / 3) continue;
                    bool isLate = progress >= kit.LateStretchFrom;
                    if (isLate && late >= kit.LateStretchMax) continue;
                    if (isLate) late++;
                }

                sites.Add(new LandmarkSite
                {
                    Kind = entry.Kind,
                    Marker = PickMarker(kit, rng),
                    Center = center,
                    Radius = entry.Radius,
                    Yaw = Mathf.Atan2(-check.TowardTrack.x, -check.TowardTrack.y) * Mathf.Rad2Deg,
                    TrackPoint = trackPoint,
                });
                used.Add(entry.Kind);
            }

            foreach (LandmarkSite site in sites) Reserve(kit, site, request);
            if (sites.Count > 0)
                Debug.Log($"[{nameof(LandmarkPlanner)}] Leg {request.LegIndex}: {string.Join(", ", sites.ConvertAll(s => $"{s.Kind}/{s.Marker}"))}.");
            return sites;
        }

        /// <summary>Trail endpoints in route space: from the track side to the landmark edge.</summary>
        public static (Vector2 From, Vector2 To) Trail(LandmarkKitSO kit, LandmarkSite site)
        {
            Vector2 dir = (site.Center - site.TrackPoint).normalized;
            return (site.TrackPoint + dir * kit.TrailStart, site.Center - dir * (site.Radius * 0.8f));
        }

        private static void Reserve(LandmarkKitSO kit, LandmarkSite site, ForestLegRequest request)
        {
            request.Glades.Add(new Vector3(site.Center.x, site.Center.y, site.Radius));
            if (site.Marker == LandmarkMarker.Beacon) return;
            (Vector2 from, Vector2 to) = Trail(kit, site);
            float length = Vector2.Distance(from, to);
            for (float d = 0f; d <= length; d += TrailClearStep)
            {
                Vector2 at = Vector2.Lerp(from, to, d / Mathf.Max(length, 0.01f));
                request.ClearZones.Add(new Vector3(at.x, at.y, TrailClearRadius));
            }
        }

        private static LandmarkEntry PickEntry(LandmarkKitSO kit, DeterministicRNG rng, HashSet<LandmarkKind> used)
        {
            // Never twice in a leg: reads better, and the pyramid's sun/fog boxes share small global arrays.
            float total = 0f;
            foreach (LandmarkEntry e in kit.Landmarks) total += used.Contains(e.Kind) ? 0f : e.Weight;
            float pick = rng.NextFloat() * total;
            foreach (LandmarkEntry e in kit.Landmarks)
            {
                if (used.Contains(e.Kind)) continue;
                pick -= e.Weight;
                if (pick < 0f) return e;
            }
            return kit.Landmarks[^1];
        }

        private static LandmarkMarker PickMarker(LandmarkKitSO kit, DeterministicRNG rng)
        {
            float beacon = kit.BeaconWeight, trash = kit.TrashTrailWeight, kitTrail = kit.KitTrailWeight;
            float pick = rng.NextFloat() * (beacon + trash + kitTrail);
            if (pick < beacon) return LandmarkMarker.Beacon;
            return pick < beacon + trash ? LandmarkMarker.TrashTrail : LandmarkMarker.KitTrail;
        }

        internal static bool OnLand(ForestLegRequest request, Vector2 center, float radius)
        {
            if (!request.IsLand(center)) return false;
            for (int i = 0; i < 12; i++)
            {
                float a = i * Mathf.PI / 6f;
                if (!request.IsLand(center + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * radius)) return false;
            }
            return true;
        }

        /// <summary>
        /// The whole footprint must lie between the leg's two stations: their facades are endless walls, so anything past
        /// them is unreachable (and its loot is despawned with the world behind the station). Pushing the center away from
        /// the track after a 90 degree turn easily lands it behind the departure station.
        /// </summary>
        internal static bool NearStation(ForestLegRequest request, Vector2 center, float reach)
        {
            if (request.StationBands.Count < 2) return true;
            Vector2 from = request.StationBands[0], to = request.StationBands[^1];
            return center.y - reach < from.x + from.y || center.y + reach > to.x - to.y;
        }

        // A trail must not start in a track blockage's heap (or where the wreck lands).
        private const float BlockageTrailMargin = 20f;

        private static bool NearBlockage(ForestLegRequest request, Vector2 trackPoint)
        {
            foreach (Vector3 zone in request.BlockedTrack)
            {
                float reach = zone.z + BlockageTrailMargin;
                if ((new Vector2(zone.x, zone.y) - trackPoint).sqrMagnitude < reach * reach) return true;
            }
            return false;
        }

        private static bool TooClose(List<LandmarkSite> sites, Vector2 center, float spacing)
        {
            foreach (LandmarkSite s in sites)
                if ((s.Center - center).sqrMagnitude < spacing * spacing) return true;
            return false;
        }
    }
}
