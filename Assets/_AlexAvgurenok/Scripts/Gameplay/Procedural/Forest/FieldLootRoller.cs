using System.Collections.Generic;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Rolls the field loot of one forest patch (data only, on its own RNG stream). Density follows the band at each
    /// point (rejection sampling, so band edges cut through patches cleanly), the patch strangeness and the leg pacing
    /// curve (unless the band is FlatAlongLeg). Each accepted spot may grow into a small heap (band Cluster). A spot is kept
    /// only on flat land, clear of the train, the power line axis, station facades, authored pickups, the hill, landmark
    /// footprints (optional), every non-grass forest piece of the patch and the other items.
    /// </summary>
    public static class FieldLootRoller
    {
        private const float SquareMetersPerHectare = 10000f;
        private const int TriesPerItem = 4;
        private const float EdgeInset = 5f;
        /// <summary>Heap mates lie this many item radii from the first item (2 = touching).</summary>
        private const float ClusterRingMin = 2.2f, ClusterRingMax = 4f;

        public static void RollPatch(ForestKitSO kit, FieldLootSO loot, ForestLegRequest request, DeterministicRNG rng,
            Vector2 min, float size, bool strange, List<ForestPlacement> forest, Vector3 hill, Transform layer, LegFieldLoot output,
            DeterministicRNG bonusRng = null)
        {
            int first = output.Items.Count;
            if (bonusRng != null) output.BonusCapacity = loot.ConditionBonusCapacity;
            RollLayer(kit, loot, request, rng, min, size, strange, forest, hill, layer, output, first, 1f, null);
            // Leg conditions: the bonus layer on its own stream, so the normal loot never shifts.
            if (bonusRng != null && loot.ConditionBonusCapacity > 0f)
                RollLayer(kit, loot, request, bonusRng, min, size, strange, forest, hill, layer, output, first, loot.ConditionBonusCapacity, bonusRng);
        }

        /// <param name="rankRng">Non-null for the bonus layer: draws each spot's BonusRank.</param>
        private static void RollLayer(ForestKitSO kit, FieldLootSO loot, ForestLegRequest request, DeterministicRNG rng,
            Vector2 min, float size, bool strange, List<ForestPlacement> forest, Vector3 hill, Transform layer, LegFieldLoot output,
            int first, float densityScale, DeterministicRNG rankRng)
        {
            float multiplier = (strange ? loot.StrangeMultiplier : loot.PlainMultiplier) * densityScale;
            // Leg pacing: per band (the hook band may stay flat), so the trial count must cover the larger of both.
            float pacing = request.LegProgressAt != null ? loot.DensityAt(request.LegProgressAt(min + Vector2.one * (size * 0.5f))) : 1f;
            float risky = request.Difficulty != null ? request.Difficulty.RiskyLoot(request.LegIndex) : 1f;
            float peak = loot.MaxPerHectare * multiplier * Mathf.Max(1f, pacing) * Mathf.Max(1f, risky);
            if (peak <= 0f) return;
            float expected = peak * size * size / SquareMetersPerHectare;
            int trials = Mathf.FloorToInt(expected) + (rng.NextFloat() < expected - Mathf.Floor(expected) ? 1 : 0);

            for (int t = 0; t < trials; t++)
            {
                for (int attempt = 0; attempt < TriesPerItem; attempt++)
                {
                    // Inset: trees of the neighbour patch (not in this list) may reach over the edge.
                    Vector2 p = min + new Vector2(EdgeInset + rng.NextFloat() * (size - 2f * EdgeInset),
                                                  EdgeInset + rng.NextFloat() * (size - 2f * EdgeInset));
                    if (!request.Track.TryNearest(p, 3, out TrackHit hit)) continue;
                    int band = loot.BandAt(hit.Distance);
                    if (band < 0) break; // outside every band: this trial is empty (keeps density honest)
                    FieldLootBand b = loot.Bands[band];
                    // Rejection on every attempt: a retry after a blocked spot must not favor any band.
                    float density = b.PerHectare * multiplier * (b.FlatAlongLeg ? 1f : pacing) * (b.GrowsWithRoute ? risky : 1f);
                    if (rng.NextFloat() * peak >= density) break;
                    if (!IsFree(kit, loot, request, p, hit, forest, hill, layer, output, first)) continue;
                    HeldItemBase prefab = Pick(b.Table, rng);
                    if (prefab == null)
                    {
                        Debug.LogError($"[{nameof(FieldLootRoller)}] Band {b.Name} of {loot.name} has no prefab.", loot);
                        break;
                    }
                    float rank = rankRng != null ? Mathf.Max(0.0001f, rankRng.NextFloat()) : 0f;
                    output.Add(new LandmarkLootSpot
                    {
                        Kind = LandmarkLootKind.Fixed, Prefab = prefab,
                        Position = layer.TransformPoint(new Vector3(p.x, 0f, p.y)),
                        Yaw = rng.NextFloat() * 360f,
                        BonusRank = rank,
                        HookBand = b.FlatAlongLeg,
                    });
                    AddClusterMates(kit, loot, request, rng, b, p, forest, hill, layer, output, first, rank);
                    break;
                }
            }
        }

        /// <summary>The rest of a spot's heap: each mate tries a few points in a ring around the first item.</summary>
        private static void AddClusterMates(ForestKitSO kit, FieldLootSO loot, ForestLegRequest request, DeterministicRNG rng,
            FieldLootBand band, Vector2 center, List<ForestPlacement> forest, Vector3 hill, Transform layer,
            LegFieldLoot output, int first, float rank)
        {
            int mates = band.RollClusterSize(rng) - 1;
            for (int m = 0; m < mates; m++)
            {
                for (int attempt = 0; attempt < TriesPerItem; attempt++)
                {
                    float angle = rng.NextFloat() * Mathf.PI * 2f;
                    float radius = rng.Range(ClusterRingMin, ClusterRingMax) * loot.ItemRadius;
                    Vector2 p = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
                    if (!request.Track.TryNearest(p, 3, out TrackHit hit)) continue;
                    if (!IsFree(kit, loot, request, p, hit, forest, hill, layer, output, first)) continue;
                    HeldItemBase prefab = Pick(band.Table, rng);
                    if (prefab == null) return;
                    output.Add(new LandmarkLootSpot
                    {
                        Kind = LandmarkLootKind.Fixed, Prefab = prefab,
                        Position = layer.TransformPoint(new Vector3(p.x, 0f, p.y)),
                        Yaw = rng.NextFloat() * 360f,
                        BonusRank = rank, // a heap comes or goes whole
                        HookBand = band.FlatAlongLeg,
                    });
                    break;
                }
            }
        }

        private static bool IsFree(ForestKitSO kit, FieldLootSO loot, ForestLegRequest request, Vector2 p, TrackHit hit,
            List<ForestPlacement> forest, Vector3 hill, Transform layer, LegFieldLoot output, int first)
        {
            float r = loot.ItemRadius;
            if (hit.Distance < loot.TrackClearance) return false;
            // Whole footprint on land: an item at the bank edge would hang over the slope.
            if (!request.IsLand(p) || !request.IsLand(p + new Vector2(r, 0f)) || !request.IsLand(p - new Vector2(r, 0f))
                || !request.IsLand(p + new Vector2(0f, r)) || !request.IsLand(p - new Vector2(0f, r))) return false;
            if (!float.IsNaN(request.PowerLineOffset) && Mathf.Abs(hit.Signed - request.PowerLineOffset) < loot.PowerLineAxisClear) return false;
            foreach (Vector2 band in request.StationBands)
                if (Mathf.Abs(p.y - band.x) < band.y + kit.Zones.FacadeMargin) return false;
            if (hill.z > 0f && Within(p, hill, r)) return false;
            foreach (Vector3 ice in request.IceFields)
                if (Within(p, ice, r + 2f)) return false;
            foreach (Vector3 zone in request.ClearZones)
                if (Within(p, zone, r)) return false;
            if (loot.KeepOutOfLandmarks)
                foreach (Vector3 glade in request.Glades)
                    if (Within(p, glade, r)) return false;

            foreach (ForestPlacement item in forest)
            {
                if (item.Piece == ForestPiece.Grass) continue;
                ForestPrefab[] prefabs = kit.Get(item.Piece);
                if (prefabs.Length == 0) continue;
                float reach = prefabs[Mathf.Min(item.Variant, prefabs.Length - 1)].Radius * item.Scale + r;
                if ((item.Position - p).sqrMagnitude < reach * reach) return false;
            }
            Vector3 world = layer.TransformPoint(new Vector3(p.x, 0f, p.y));
            float gap = r * 2f;
            for (int i = first; i < output.Items.Count; i++)
                if ((output.Items[i].Position - world).sqrMagnitude < gap * gap) return false;
            return true;
        }

        private static bool Within(Vector2 p, Vector3 circle, float radius)
        {
            float reach = circle.z + radius;
            return (p - new Vector2(circle.x, circle.y)).sqrMagnitude < reach * reach;
        }

        private static HeldItemBase Pick(LandmarkLootEntry[] table, DeterministicRNG rng)
        {
            if (table == null) return null;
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
