using System.Collections;
using System.Collections.Generic;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>One planned frost field (route space XZ).</summary>
    public struct FrostFieldSite
    {
        public Vector2 Center;
        public float Radius;
    }

    /// <summary>
    /// Frost fields of a leg. Plan (before the forest: reserves the ice in ForestLegRequest.IceFields, so nothing grows
    /// on it and no field loot lands there) and Build (after it). Built the same on every machine: the zone is a plain
    /// MonoBehaviour, its trigger and particles are proximity-gated by WorldItemActivationDirector; the ice and the
    /// spikes are instanced scatter data (distance-culled per camera). Center loot goes to a LegFieldLoot (server).
    /// </summary>
    public static class FrostFieldBuilder
    {
        public const string RootName = "FrostFields";
        private const int Attempts = 50;

        public static List<FrostFieldSite> Plan(FrostFieldKitSO kit, ForestLegRequest request)
        {
            var sites = new List<FrostFieldSite>();
            if (kit == null || request.LegIndex < kit.FirstLeg || request.Cells.Count == 0) return sites;

            DeterministicRNG rng = request.Rng.GetStream($"Frost.{request.LegIndex}");
            // Route difficulty: more fields on later legs (max gets the whole bonus, min half).
            int bonus = request.Difficulty != null ? request.Difficulty.FrostFieldBonus(request.LegIndex) : 0;
            int wanted = rng.Range(kit.PerLeg.x + bonus / 2, kit.PerLeg.y + bonus + 1);
            for (int attempt = 0; attempt < Attempts && sites.Count < wanted; attempt++)
            {
                float radius = rng.Range(kit.Radius.x, kit.Radius.y);
                Vector2Int cell = request.Cells[rng.Range(0, request.Cells.Count)];
                var p = new Vector2((cell.x + rng.Range(-0.5f, 0.5f)) * request.TileSize, (cell.y + rng.Range(0f, 1f)) * request.TileSize);
                if (!request.Track.TryNearest(p, 2, out TrackHit hit) || hit.Signed <= 0f) continue;

                float minCenter = radius + kit.MinEdgeFromTrack;
                if (kit.MaxCenterFromTrack <= minCenter) continue;
                Vector2 center = p - hit.TowardTrack * (rng.Range(minCenter, kit.MaxCenterFromTrack) - hit.Distance);
                // Measured against every stretch of track (turns), not only the one we pushed away from.
                if (!request.Track.TryNearest(center, 3, out TrackHit check) || check.Distance < minCenter - 1f) continue;
                if (!LandmarkPlanner.OnLand(request, center, radius)) continue;
                if (LandmarkPlanner.NearStation(request, center, radius + kit.StationMargin)) continue;
                if (Overlaps(request.Glades, center, radius + kit.LandmarkGap)) continue;
                if (Overlaps(request.ClearZones, center, radius + 2f)) continue;
                if (Overlaps(request.IceFields, center, radius + kit.Gap)) continue;

                sites.Add(new FrostFieldSite { Center = center, Radius = radius });
                request.IceFields.Add(new Vector3(center.x, center.y, radius));
            }
            if (sites.Count > 0)
                Debug.Log($"[{nameof(FrostFieldBuilder)}] Leg {request.LegIndex}: {sites.Count} frost fields " +
                          $"({string.Join(", ", sites.ConvertAll(s => $"r{s.Radius:0}"))}).");
            return sites;
        }

        public static IEnumerator BuildLeg(FrostFieldKitSO kit, Transform parent, int legIndex, RNGManager rng,
            List<FrostFieldSite> sites, bool rollLoot, StreamingBudget budget)
        {
            if (sites.Count == 0) yield break;
            ChunkScatterLayer layer = ChunkScatterLayer.Create(parent, RootName);
            Transform t = layer.transform;
            LegFieldLoot loot = null;
            if (rollLoot && kit.Loot.Length > 0)
            {
                loot = layer.gameObject.AddComponent<LegFieldLoot>();
                loot.Init(legIndex);
            }

            budget.BeginFrame();
            for (int i = 0; i < sites.Count; i++)
            {
                FrostFieldSite site = sites[i];
                DeterministicRNG r = rng.GetStream($"FrostBuild.{legIndex}.{i}");
                var local = new Vector3(site.Center.x, 0f, site.Center.y);

                if (kit.ZonePrefab != null)
                {
                    GameObject zone = Object.Instantiate(kit.ZonePrefab, t);
                    zone.name = $"FrostField_{i}";
                    zone.transform.SetLocalPositionAndRotation(local, Quaternion.identity);
                    if (zone.TryGetComponent(out FrostAnomalyZone frost)) frost.Configure(site.Radius);
                    else Debug.LogError($"[{nameof(FrostFieldBuilder)}] {kit.ZonePrefab.name} has no {nameof(FrostAnomalyZone)}.", kit);
                }
                if (kit.IceDisc != null)
                    layer.Add(kit.IceDisc, local + Vector3.up * (kit.DiscThickness * 0.5f + kit.DiscLift), Quaternion.Euler(0f, r.Range(0f, 360f), 0f),
                              Vector3.Scale(kit.IceDisc.transform.localScale, new Vector3(site.Radius * 2f, kit.DiscThickness, site.Radius * 2f)));

                EmitSpikes(kit, layer, r, site, local);
                if (loot != null) EmitLoot(kit, loot, rng.GetStream($"FrostLoot.{legIndex}.{i}"), t, local); // own stream: spike tuning never reshuffles loot

                if (budget.Exhausted) { yield return null; budget.BeginFrame(); }
            }
            if (loot != null) loot.MarkReady();
        }

        private static void EmitSpikes(FrostFieldKitSO kit, ChunkScatterLayer layer, DeterministicRNG r, FrostFieldSite site, Vector3 local)
        {
            if (kit.Spikes.Length == 0) return;
            int count = r.Range(kit.SpikesPerField.x, kit.SpikesPerField.y + 1);
            float outer = Mathf.Max(kit.SpikeRing.x + 1f, site.Radius * kit.SpikeRing.y);
            for (int n = 0; n < count; n++)
            {
                LandmarkPiece piece = kit.Spikes[r.Range(0, kit.Spikes.Length)];
                if (piece.Prefab == null) continue;
                float angle = r.Range(0f, Mathf.PI * 2f);
                float dist = Mathf.Sqrt(r.Range(kit.SpikeRing.x * kit.SpikeRing.x, outer * outer));
                Vector3 at = local + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * dist;
                // Slight lean: ice pushed up through the crust, not planted.
                Quaternion rot = Quaternion.Euler(r.Range(-12f, 12f), r.Range(0f, 360f), r.Range(-12f, 12f));
                Vector2 range = r.NextFloat() < kit.BigSpikeChance ? kit.BigSpikeScale : kit.SpikeScale;
                float scale = r.Range(range.x, range.y);
                layer.Add(piece.Prefab, at - Vector3.up * 0.15f, rot, piece.Prefab.transform.localScale * scale);
            }
        }

        private static void EmitLoot(FrostFieldKitSO kit, LegFieldLoot loot, DeterministicRNG r, Transform t, Vector3 local)
        {
            if (r.NextFloat() >= kit.LootChance) return;
            int count = r.Range(kit.LootCount.x, kit.LootCount.y + 1);
            for (int n = 0; n < count; n++)
            {
                HeldItemBase prefab = Pick(kit.Loot, r);
                if (prefab == null)
                {
                    Debug.LogError($"[{nameof(FrostFieldBuilder)}] Loot table of {kit.name} has no prefab.", kit);
                    return;
                }
                float angle = n * 2.4f + r.Range(0f, 1f);
                Vector3 at = local + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * (n == 0 ? r.Range(0f, 0.6f) : 1.8f);
                loot.Add(new LandmarkLootSpot
                {
                    Kind = LandmarkLootKind.Fixed, Prefab = prefab, Position = t.TransformPoint(at), Yaw = r.Range(0f, 360f),
                    Origin = ItemOrigin.FrostCenter,
                });
            }
        }

        private static bool Overlaps(List<Vector3> circles, Vector2 center, float reach)
        {
            foreach (Vector3 c in circles)
            {
                float d = reach + c.z;
                if ((new Vector2(c.x, c.y) - center).sqrMagnitude < d * d) return true;
            }
            return false;
        }

        private static HeldItemBase Pick(LandmarkLootEntry[] table, DeterministicRNG rng)
        {
            float total = 0f;
            foreach (LandmarkLootEntry e in table) total += e.Prefab != null ? e.Weight : 0f;
            float pick = rng.NextFloat() * total;
            foreach (LandmarkLootEntry e in table)
            {
                if (e.Prefab == null) continue;
                pick -= e.Weight;
                if (pick < 0f) return e.Prefab;
            }
            return null;
        }
    }
}
