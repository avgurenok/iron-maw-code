using Avgurenok.API;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Builds one kind of landmark into a context (strategy; one class per kind).</summary>
    public interface ILandmarkRecipe
    {
        void Emit(LandmarkContext c);
    }

    /// <summary>Concrete spikes erupting from the ground: dense, tall core, shards at the rim, some fallen.</summary>
    public sealed class SpikeFieldRecipe : ILandmarkRecipe
    {
        private const float Density = 0.05f;   // spikes per m^2 of the annulus
        private const float Gap = 0.9f;         // between two spike bases, m
        private const float LootClearance = 1.4f;
        private const int LootCandidates = 36;

        public void Emit(LandmarkContext c) => Field(c, 0f, c.Site.Radius, LootCandidates);

        /// <summary>Spikes in the annulus inner..outer; then candidate loot spots between them.</summary>
        public static void Field(LandmarkContext c, float inner, float outer, int lootCandidates)
        {
            LandmarkKitSO kit = c.Kit;
            DeterministicRNG rng = c.Rng;
            if (kit.Spikes.Length == 0) return;
            float area = Mathf.PI * (outer * outer - inner * inner);
            int wanted = Mathf.RoundToInt(area * Density);
            int placed = 0;
            for (int attempt = 0; attempt < wanted * 6 && placed < wanted; attempt++)
            {
                // Squared falloff toward the rim: the core is a thicket, the edge leaks into the forest.
                float r = Mathf.Lerp(inner, outer, Mathf.Pow(rng.NextFloat(), 0.8f));
                float a = rng.Range(0f, Mathf.PI * 2f);
                var p = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r;
                float t = Mathf.InverseLerp(0f, outer, r);

                LandmarkPiece piece = t > 0.82f && kit.Shards.Length > 0 && rng.NextFloat() < 0.6f
                    ? kit.Shards[rng.Range(0, kit.Shards.Length)]
                    : PickSpike(kit, rng, t);
                float scale = rng.Range(0.75f, 1.25f) * Mathf.Lerp(1.15f, 0.8f, t);
                float baseRadius = piece.Radius * scale;
                if (!c.IsFree(p, baseRadius + Gap)) continue;

                float lean, sink = 0f;
                float roll = rng.NextFloat();
                if (roll < 0.07f) { lean = rng.Range(58f, 78f); sink = -0.4f; }
                else if (roll < 0.35f) lean = rng.Range(12f, 26f);
                else lean = rng.Range(0f, 10f);
                float leanDir = rng.Range(0f, 360f);
                Quaternion rotation = Quaternion.AngleAxis(lean, Quaternion.Euler(0f, leanDir, 0f) * Vector3.right)
                                      * Quaternion.Euler(0f, rng.Range(0f, 360f), 0f);
                c.Scatter(piece.Prefab, p, rotation, scale, sink);
                c.Block(p, baseRadius);
                if (lean > 45f) BlockFallen(c, p, leanDir, piece.Height * scale);
                placed++;
            }

            int loot = 0;
            for (int attempt = 0; attempt < lootCandidates * 5 && loot < lootCandidates; attempt++)
            {
                float r = Mathf.Lerp(inner, outer * 0.85f, Mathf.Sqrt(rng.NextFloat()));
                float a = rng.Range(0f, Mathf.PI * 2f);
                var p = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r;
                if (!c.IsFree(p, LootClearance)) continue;
                c.Loot(p);
                c.Block(p, 0.6f);
                loot++;
            }
        }

        private static LandmarkPiece PickSpike(LandmarkKitSO kit, DeterministicRNG rng, float t)
        {
            // Spikes are sorted tall first by the kit builder: the core draws from the tall end.
            int n = kit.Spikes.Length;
            float bias = Mathf.Clamp01(t + rng.Range(-0.35f, 0.35f));
            return kit.Spikes[Mathf.Clamp(Mathf.FloorToInt(bias * n), 0, n - 1)];
        }

        // A fallen spike lies along its lean direction: block that strip, not just its base.
        private static void BlockFallen(LandmarkContext c, Vector2 p, float leanDir, float length)
        {
            Vector3 d3 = Quaternion.Euler(0f, leanDir, 0f) * Vector3.forward;
            var d = new Vector2(d3.x, d3.z);
            for (float s = 2f; s < length * 0.8f; s += 2.5f) c.Block(p + d * s, 1.2f);
        }
    }

    /// <summary>The concrete pyramid (dark inside, loot on its floor) ringed by a spike field; the doorway stays open.</summary>
    public sealed class SpikePyramidRecipe : ILandmarkRecipe
    {
        public void Emit(LandmarkContext c)
        {
            float yaw = 90f * c.Rng.Range(0, 4);
            GameObject pyramid = c.Place(c.Kit.Pyramid, Vector2.zero, yaw);
            c.Block(Vector2.zero, c.Kit.PyramidRadius);
            // Keep a lane from the doorway out to the rim, plus one toward the track (the way players come in).
            Transform door = pyramid != null ? pyramid.transform.Find(LandmarkNames.Door) : null;
            if (door != null)
            {
                Vector3 route = pyramid.transform.parent.InverseTransformPoint(door.position);
                Lane(c, c.ToSite(new Vector2(route.x, route.z)).normalized, c.Kit.PyramidRadius * 0.5f, c.Site.Radius);
            }
            Lane(c, Vector2.down, c.Kit.PyramidRadius, c.Site.Radius);
            SpikeFieldRecipe.Field(c, c.Kit.PyramidRadius + 1f, c.Site.Radius, 14);
        }

        private static void Lane(LandmarkContext c, Vector2 dir, float from, float to)
        {
            for (float s = from; s <= to; s += 2.5f) c.Block(dir * s, 2.2f);
        }
    }

    /// <summary>A Carrier like the crew's own, upside down, snowed over, far from any rail. Loot lies spilled around it.</summary>
    public sealed class CarrierWreckRecipe : ILandmarkRecipe
    {
        public void Emit(LandmarkContext c)
        {
            c.Place(c.Kit.Wreck, Vector2.zero, c.Rng.Range(-60f, 60f) + 90f);
            c.Block(Vector2.zero, c.Kit.WreckRadius);
            // A few shards torn up where it landed.
            for (int i = 0; i < 6 && c.Kit.Shards.Length > 0; i++)
            {
                float a = c.Rng.Range(0f, Mathf.PI * 2f), r = c.Kit.WreckRadius + c.Rng.Range(1f, 6f);
                var p = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r;
                LandmarkPiece shard = c.Kit.Shards[c.Rng.Range(0, c.Kit.Shards.Length)];
                c.Scatter(shard.Prefab, p, Quaternion.Euler(c.Rng.Range(20f, 70f), c.Rng.Range(0f, 360f), 0f), c.Rng.Range(0.5f, 0.9f), -0.3f);
            }
        }
    }

    /// <summary>A Latin cross laid out on the ground in meat: too many pieces for one Contributor to carry off.</summary>
    public sealed class MeatCrossRecipe : ILandmarkRecipe
    {
        // Latin cross, 15 m tall: the top (+Z, away from the track) arm 3.75 m, side arms 4.2 m, the foot 11.25 m.
        private const float BarAt = 3.75f, Zigzag = 0.28f;
        [NoAutoStaticsCleanup] private static readonly float[] BeamZ = { -7.5f, -5.6f, -3.7f, -1.8f, 1.9f, 5.6f, 7.5f }; // the crossing is at BarAt
        [NoAutoStaticsCleanup] private static readonly float[] BarX = { -4.2f, -2.1f, 2.1f, 4.2f };

        public void Emit(LandmarkContext c)
        {
            if (c.Kit.Meat == null) return;
            // The foot points at the track: from the train the cross reads upright. The beam zigzags to look thicker.
            for (int i = 0; i < BeamZ.Length; i++)
                c.Fixed(c.Kit.Meat, new Vector2((i % 2 == 0 ? -Zigzag : Zigzag) + c.Rng.Range(-0.08f, 0.08f), BeamZ[i]),
                    c.Rng.Range(-15f, 15f), false);
            c.Fixed(c.Kit.Meat, new Vector2(c.Rng.Range(-0.1f, 0.1f), BarAt), c.Rng.Range(-15f, 15f), false);
            foreach (float x in BarX)
                c.Fixed(c.Kit.Meat, new Vector2(x, BarAt + (x < 0f ? -Zigzag : Zigzag) * 0.5f + c.Rng.Range(-0.08f, 0.08f)),
                    90f + c.Rng.Range(-15f, 15f), false);
        }
    }

    /// <summary>An Institute waiting area in the snow: barrier lanes, bench rows, screens, two lamps and nobody.</summary>
    public sealed class WaitingQueueRecipe : ILandmarkRecipe
    {
        public void Emit(LandmarkContext c)
        {
            LandmarkKitSO kit = c.Kit;
            // Front: screens and loudspeakers face the queue (the queue faces away from the track, +Z).
            for (int i = 0; i < kit.QueueFront.Length; i++)
            {
                float x = (i - (kit.QueueFront.Length - 1) * 0.5f) * 5f;
                c.Scatter(kit.QueueFront[i].Prefab, new Vector2(x, 10f), Quaternion.Euler(0f, 180f, 0f), 1f);
            }
            // Barrier lanes, 3 x 3 pieces.
            for (int lane = -1; lane <= 1; lane++)
            for (int row = 0; row < 3; row++)
                c.Scatter(kit.QueueBarrier.Prefab, new Vector2(lane * 3.4f, 5f - row * 3.4f), Quaternion.Euler(0f, lane == 0 ? 0f : 180f, 0f), 1f);
            // Bench rows behind the lanes; loot candidates on the ground between them.
            for (int row = 0; row < 3; row++)
            {
                float z = -6.5f - row * 2.6f;
                c.Scatter(kit.Bench.Prefab, new Vector2(-4.2f, z), Quaternion.identity, 1f);
                c.Scatter(kit.Bench.Prefab, new Vector2(4.2f, z), Quaternion.identity, 1f);
                for (float x = -7.2f; x <= 7.21f; x += 1.8f)
                    c.Loot(new Vector2(x + c.Rng.Range(-0.2f, 0.2f), z - 1.3f));
            }
            for (int i = -1; i <= 1; i += 2)
                for (int k = 0; k < 2; k++)
                    c.Loot(new Vector2(i * 1.7f, 3.5f - k * 3.4f));

            // Two lamp posts: the only lights here (shadowless, fog glow only).
            for (int i = -1; i <= 1; i += 2)
            {
                var p = new Vector2(i * 9f, 2f);
                c.Scatter(kit.LampPost.Prefab, p, Quaternion.Euler(0f, i < 0 ? 0f : 180f, 0f), 1f);
                c.Place(kit.QueueLight, p, 0f, 1f, Mathf.Max(2f, kit.LampPost.Height - 1.4f));
            }
        }
    }

    public static class LandmarkNames
    {
        public const string Door = "Door";
        public const string RootName = "Landmarks";
    }
}
