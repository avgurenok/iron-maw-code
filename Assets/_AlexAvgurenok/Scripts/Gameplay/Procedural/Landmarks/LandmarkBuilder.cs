using System.Collections;
using System.Collections.Generic;
using Avgurenok.API;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Builds a leg's planned landmarks under Leg_NN/Landmarks: meshes into one instanced ChunkScatterLayer, scripted
    /// parts (buildings, beacon, lights) as GameObjects, loot as LegLandmarks spots for the server spawner. Runs on every
    /// machine with the same result (seeded streams only).
    /// </summary>
    [NoAutoStaticsCleanup] // immutable recipe table, stateless recipes
    public static class LandmarkBuilder
    {
        private static readonly Dictionary<LandmarkKind, ILandmarkRecipe> Recipes = new()
        {
            [LandmarkKind.SpikeField] = new SpikeFieldRecipe(),
            [LandmarkKind.SpikePyramid] = new SpikePyramidRecipe(),
            [LandmarkKind.CarrierWreck] = new CarrierWreckRecipe(),
            [LandmarkKind.MeatCross] = new MeatCrossRecipe(),
            [LandmarkKind.WaitingQueue] = new WaitingQueueRecipe(),
        };

        public static IEnumerator BuildLeg(LandmarkKitSO kit, Transform parent, int legIndex, RNGManager rng,
            List<LandmarkSite> sites, StreamingBudget budget)
        {
            if (sites.Count == 0) yield break;
            ChunkScatterLayer layer = ChunkScatterLayer.Create(parent, LandmarkNames.RootName);
            LegLandmarks data = layer.gameObject.AddComponent<LegLandmarks>();
            data.Init(kit, legIndex,rng.GetStream($"LandmarkLoot.{legIndex}"));
            data.SetSites(sites);

            budget.BeginFrame();
            for (int i = 0; i < sites.Count; i++)
            {
                LandmarkSite site = sites[i];
                var context = new LandmarkContext(kit, layer, data, rng.GetStream($"Landmark.{legIndex}.{i}"), site, i);
                BlockMarker(context);
                if (Recipes.TryGetValue(site.Kind, out ILandmarkRecipe recipe)) recipe.Emit(context);
                else Debug.LogError($"[{nameof(LandmarkBuilder)}] No recipe for {site.Kind}.", layer);
                EmitMarker(context);
                Debug.Log($"[{nameof(LandmarkBuilder)}] Leg {legIndex}: {site.Kind} ({site.Marker}) at {site.Center}, {context.Objects} objects.", layer);
                if (budget.Exhausted) { yield return null; budget.BeginFrame(); }
            }
            data.MarkReady();
        }

        /// <summary>The beacon spot and the last stretch of a trail inside the footprint stay free of spikes.</summary>
        private static void BlockMarker(LandmarkContext c)
        {
            if (c.Site.Marker == LandmarkMarker.Beacon) { c.Block(BeaconSpot(c), 3f); return; }
            for (float z = -c.Site.Radius; z <= -c.Site.Radius * 0.4f; z += 2.5f) c.Block(new Vector2(0f, z), 2f);
        }

        // On the track-facing rim, so the mast is never hidden behind the landmark itself.
        private static Vector2 BeaconSpot(LandmarkContext c) => new(4f, -c.Site.Radius * 0.75f);

        private static void EmitMarker(LandmarkContext c)
        {
            LandmarkKitSO kit = c.Kit;
            switch (c.Site.Marker)
            {
                case LandmarkMarker.Beacon:
                    c.Place(kit.BeaconPrefab, BeaconSpot(c), c.Rng.Range(0f, 360f), kit.BeaconScale);
                    break;
                case LandmarkMarker.TrashTrail:
                    EmitTrashTrail(c);
                    break;
                case LandmarkMarker.KitTrail:
                    int side = c.Rng.NextBool() ? 1 : -1;
                    Trail(c, kit.KitSpacing, (p, yaw) =>
                    {
                        if (kit.KitTrail.Length == 0) return;
                        LandmarkPiece piece = kit.KitTrail[c.Rng.Range(0, kit.KitTrail.Length)];
                        // The trail runs along the site's Z axis, so sideways is X.
                        var sideways = new Vector2(side * (1.6f + piece.Radius), 0f);
                        c.Scatter(piece.Prefab, p + sideways, Quaternion.Euler(0f, yaw + c.Rng.Range(-25f, 25f) + (side > 0 ? 0f : 180f), 0f), 1f);
                        side = -side;
                    });
                    break;
            }
        }

        /// <summary>Junk from close to the track; one big upright Remnant among the first three items, paper sheets carry notes.</summary>
        private static void EmitTrashTrail(LandmarkContext c)
        {
            LandmarkKitSO kit = c.Kit;
            if (kit.TrashTrail.Length == 0) return;
            int baitAt = kit.TrailBait.Length > 0 ? c.Rng.Range(0, 3) : -1;
            int index = 0;

            void Drop(Vector2 p, float yaw)
            {
                if (index++ == baitAt)
                {
                    HeldItemBase bait = kit.TrailBait[c.Rng.Range(0, kit.TrailBait.Length)];
                    if (bait != null) { c.Fixed(bait, p, yaw + c.Rng.Range(-40f, 40f), false); return; }
                }
                if (kit.TrailStake != null && index > 2 && c.Rng.NextFloat() < kit.StakeShare)
                {
                    Stake(p + new Vector2(c.Rng.Range(-1.2f, 1.2f), 0f));
                    return;
                }
                HeldItemBase item = kit.TrashTrail[c.Rng.Range(0, kit.TrashTrail.Length)];
                string note = item is PaperSheet ? LandmarkNotes.Pick(c.Rng) : null;
                c.Fixed(item, p, yaw + c.Rng.Range(-40f, 40f), true, note);
            }

            (Vector2 from, Vector2 to) = LandmarkPlanner.Trail(kit, c.Site);
            Vector2 a = c.ToSite(from), b = c.ToSite(to);
            Vector2 dir = (b - a).normalized;
            float trailYaw = Mathf.Atan2(dir.x, dir.y) * Mathf.Rad2Deg;

            // Paper faces back to the track, so the train sees it.
            void Stake(Vector2 p)
            {
                GameObject stake = c.Place(kit.TrailStake, p, trailYaw + 180f + c.Rng.Range(-35f, 35f));
                if (stake != null && stake.TryGetComponent(out TrailStake dress)) dress.Dress(c.Rng);
            }

            // A stake always stands at the trail start: the one thing that reads from the moving train.
            Stake(a + new Vector2(dir.y, -dir.x) * c.Rng.Range(-1f, 1f));

            // Sometimes a lit flashlight by the track, beam straight along the trail.
            Vector2 back = -dir * Mathf.Max(0f, kit.TrailStart - kit.TrashFirstItem);
            if (kit.TrailFlashlight != null && c.Rng.NextFloat() < kit.FlashlightChance)
                c.Fixed(kit.TrailFlashlight, a + back + new Vector2(dir.y, -dir.x) * 1.2f, trailYaw + c.Rng.Range(-4f, 4f), false);

            // First item closer to the railroad than the trail proper.
            Drop(a + back, c.Rng.Range(-10f, 10f));
            Trail(c, kit.TrashSpacing, Drop);
        }

        /// <summary>Walks the trail from the track side to the landmark rim, calling <paramref name="drop"/> every step.</summary>
        private static void Trail(LandmarkContext c, float spacing, System.Action<Vector2, float> drop)
        {
            (Vector2 from, Vector2 to) = LandmarkPlanner.Trail(c.Kit, c.Site);
            Vector2 a = c.ToSite(from), b = c.ToSite(to);
            float length = Vector2.Distance(a, b);
            float phase = c.Rng.Range(0f, 10f);
            for (float s = c.Rng.Range(0f, spacing * 0.5f); s <= length; s += spacing * c.Rng.Range(0.8f, 1.2f))
            {
                // Gentle wander so it reads as a trail, not a ruler line.
                float wander = Mathf.Sin(s * 0.08f + phase) * 1.4f;
                Vector2 p = Vector2.Lerp(a, b, s / Mathf.Max(length, 0.01f)) + new Vector2(wander, 0f);
                drop(p, c.Rng.Range(-10f, 10f));
            }
        }
    }
}
