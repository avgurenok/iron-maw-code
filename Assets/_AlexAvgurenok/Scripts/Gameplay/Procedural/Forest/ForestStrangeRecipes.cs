using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using static Avgurenok.Gameplay.ForestPiece;

namespace Avgurenok.Gameplay
{
    // ---------------------------------------------------------------- quiet oddities (on top of a normal patch)
    // Rule of thumb: from the moving train each one reads as ordinary forest; on foot, after a while, it doesn't.

    /// <summary>One tree has an exact copy a step away: same model, size and turn.</summary>
    public sealed class TwinTrees : IForestOddity
    {
        public string Name => "Twins";

        public void Apply(ForestPatch p)
        {
            int index = RandomTree(p);
            if (index < 0) return;
            ForestPlacement twin = p.Items[index];
            float angle = p.Rng.Range(0f, Mathf.PI * 2f);
            twin.Position += new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * p.Rng.Range(1.1f, 1.5f);
            p.Items.Add(twin);
        }

        internal static int RandomTree(ForestPatch p)
        {
            int start = p.Rng.Range(0, Mathf.Max(1, p.Items.Count));
            for (int k = 0; k < p.Items.Count; k++)
            {
                int i = (start + k) % p.Items.Count;
                if (ForestPatch.IsTree(p.Items[i].Piece)) return i;
            }
            return -1;
        }
    }

    /// <summary>Every object of the patch faces exactly the same way.</summary>
    public sealed class SameYaw : IForestOddity
    {
        public string Name => "SameYaw";

        public void Apply(ForestPatch p)
        {
            float yaw = p.Rng.Range(0f, 360f);
            for (int i = 0; i < p.Items.Count; i++)
            {
                ForestPlacement item = p.Items[i];
                item.Yaw = yaw;
                p.Items[i] = item;
            }
        }
    }

    /// <summary>All trees are one model at one size: a forest copied from a single tree.</summary>
    public sealed class CloneTrees : IForestOddity
    {
        public string Name => "Clones";

        public void Apply(ForestPatch p)
        {
            int index = TwinTrees.RandomTree(p);
            if (index < 0) return;
            ForestPlacement model = p.Items[index];
            for (int i = 0; i < p.Items.Count; i++)
            {
                ForestPlacement item = p.Items[i];
                if (!ForestPatch.IsTree(item.Piece)) continue;
                item.Piece = model.Piece;
                item.Variant = model.Variant;
                item.Scale = model.Scale;
                p.Items[i] = item;
            }
        }
    }

    /// <summary>The trees lean a few degrees toward the track, as if watching the train go by.</summary>
    public sealed class LeanTowardTrack : IForestOddity
    {
        public string Name => "Lean";

        public void Apply(ForestPatch p)
        {
            float degrees = p.Rng.Range(8f, 12f);
            for (int i = 0; i < p.Items.Count; i++)
            {
                ForestPlacement item = p.Items[i];
                if (!ForestPatch.IsTree(item.Piece)) continue;
                item.Lean = degrees;
                item.LeanDirection = p.Across;
                p.Items[i] = item;
            }
        }
    }

    /// <summary>A short fence in the middle of the forest, fencing nothing.</summary>
    public sealed class FenceToNowhere : IForestOddity
    {
        public string Name => "FenceToNowhere";

        public void Apply(ForestPatch p)
        {
            Vector2 start = p.RandomPoint(12f);
            float angle = p.Rng.Range(0f, 360f);
            Vector2 dir = new(Mathf.Sin(angle * Mathf.Deg2Rad), Mathf.Cos(angle * Mathf.Deg2Rad));
            int segments = p.Rng.Range(3, 6);
            int variant = p.Rng.Range(0, 8);
            p.RemoveWithin(start + dir * segments * 1.5f, segments * 1.6f, i => !ForestPatch.IsTree(i.Piece));
            for (int i = 0; i < segments; i++)
                p.Add(Fence, start + dir * (i * 3f), 1f, 1f, variant, angle + 90f);
        }
    }

    /// <summary>Planks stacked neatly, square to the track, as if left there this morning.</summary>
    public sealed class NeatPlanks : IForestOddity
    {
        public string Name => "NeatPlanks";

        public void Apply(ForestPatch p)
        {
            Vector2 at = p.RandomPoint(8f);
            p.RemoveWithin(at, 3.5f);
            float yaw = Mathf.Atan2(p.Along.x, p.Along.y) * Mathf.Rad2Deg;
            p.Add(Planks, at, 1f, 1f, yaw: yaw);
        }
    }

    /// <summary>Stumps in a perfect circle, cut at the same height.</summary>
    public sealed class StumpRing : IForestOddity
    {
        public string Name => "StumpRing";

        public void Apply(ForestPatch p)
        {
            Vector2 center = p.RandomPoint(10f);
            float radius = p.Rng.Range(3.5f, 5f);
            p.RemoveWithin(center, radius + 2f);
            int count = p.Rng.Range(5, 8);
            int variant = p.Rng.Range(0, 2);
            float phase = p.Rng.Range(0f, Mathf.PI);
            for (int i = 0; i < count; i++)
            {
                float a = phase + i * Mathf.PI * 2f / count;
                p.Add(Stump, center + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * radius, 0.8f, 0.8f, variant, a * Mathf.Rad2Deg);
            }
        }
    }

    /// <summary>One tree stands in a clean circle of snow: nothing grows near it.</summary>
    public sealed class BareCircle : IForestOddity
    {
        public string Name => "BareCircle";

        public void Apply(ForestPatch p)
        {
            int index = TwinTrees.RandomTree(p);
            if (index < 0) return;
            ForestPlacement tree = p.Items[index];
            float radius = p.Rng.Range(10f, 14f);
            p.Items.RemoveAll(i => (i.Position - tree.Position).sqrMagnitude < radius * radius);
            p.Items.Add(tree);
        }
    }

    /// <summary>Trees get taller strictly along the track, like a size chart.</summary>
    public sealed class SortedByHeight : IForestOddity
    {
        public string Name => "Sorted";

        public void Apply(ForestPatch p)
        {
            for (int i = 0; i < p.Items.Count; i++)
            {
                ForestPlacement item = p.Items[i];
                if (!ForestPatch.IsTree(item.Piece)) continue;
                float t = Mathf.Clamp01(Vector2.Dot(item.Position - p.Min, p.Along.normalized) / p.Size * 0.7f + 0.3f);
                item.Piece = item.Piece is Birch or YoungBirch ? Birch : Spruce;
                item.Variant = p.VariantByHeight(item.Piece, t);
                item.Scale = Mathf.Lerp(0.75f, 1.2f, t);
                p.Items[i] = item;
            }
        }
    }

    // ---------------------------------------------------------------- deep anomalies (replace the patch)
    // Only past MidEnd: you have to walk into the cold to find them.

    /// <summary>Base for anomalies set inside dense spruce, so the shape reads against the forest.</summary>
    [NoAutoStaticsCleanup] // stateless shared recipe
    public abstract class ForestAnomaly : IForestRecipe
    {
        private static readonly SpruceForest Dense = new();

        public abstract string Name { get; }
        public abstract void Emit(ForestPatch p);

        protected static void DenseForest(ForestPatch p) => Dense.Emit(p);

        protected static Vector2 Local(ForestPatch p, float along, float across) =>
            p.Center + p.Along * along + new Vector2(-p.Along.y, p.Along.x) * across;
    }

    /// <summary>Plantation rows: one species, one size, perfect grid square to the track.</summary>
    public sealed class PlantedRows : ForestAnomaly
    {
        public override string Name => "Rows";

        public override void Emit(ForestPatch p)
        {
            ForestPiece piece = p.Rng.NextFloat() < 0.6f ? Spruce : Birch;
            int variant = p.Rng.Range(0, 8);
            float spacing = p.Rng.Range(5.5f, 7f), yaw = p.Rng.Range(0f, 360f);
            float half = p.Size * 0.5f - 1f;
            for (float a = -half; a <= half; a += spacing)
            for (float b = -half; b <= half; b += spacing)
                p.Add(piece, Local(p, a, b), 1f, 1f, variant, yaw);
            p.Scatter(8f, 0.15f, pos => p.Add(Grass, pos));
        }
    }

    /// <summary>A perfectly square glade cut into dense forest.</summary>
    public sealed class SquareGlade : ForestAnomaly
    {
        public override string Name => "SquareGlade";

        public override void Emit(ForestPatch p)
        {
            DenseForest(p);
            float half = p.Rng.Range(10f, 15f);
            Vector2 c = p.Center, along = p.Along, across = new(-p.Along.y, p.Along.x);
            p.Items.RemoveAll(i =>
            {
                Vector2 d = i.Position - c;
                return Mathf.Abs(Vector2.Dot(d, along)) < half && Mathf.Abs(Vector2.Dot(d, across)) < half;
            });
        }
    }

    /// <summary>Birches in an exact ring around an empty center.</summary>
    public sealed class TreeRing : ForestAnomaly
    {
        public override string Name => "Ring";

        public override void Emit(ForestPatch p)
        {
            DenseForest(p);
            float radius = p.Rng.Range(8f, 12f);
            p.RemoveWithin(p.Center, radius + 3f);
            int count = Mathf.RoundToInt(radius * 1.2f);
            int variant = p.Rng.Range(0, 8);
            for (int i = 0; i < count; i++)
            {
                float a = i * Mathf.PI * 2f / count;
                p.Add(Birch, p.Center + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * radius, 1f, 1f, variant, a * Mathf.Rad2Deg);
            }
        }
    }

    /// <summary>An avenue: two straight rows leading away from the track into the forest, toward nothing.</summary>
    public sealed class Avenue : ForestAnomaly
    {
        public override string Name => "Avenue";

        public override void Emit(ForestPatch p)
        {
            DenseForest(p);
            float half = p.Rng.Range(3f, 4.5f);
            Vector2 c = p.Center, along = p.Along;
            p.Items.RemoveAll(i => Mathf.Abs(Vector2.Dot(i.Position - c, along)) < half + 2.5f);
            int variant = p.Rng.Range(0, 8);
            for (float b = -p.Size * 0.5f + 2f; b < p.Size * 0.5f; b += 7f)
            {
                p.Add(Birch, Local(p, -half, b), 1f, 1f, variant, 0f);
                p.Add(Birch, Local(p, half, b), 1f, 1f, variant, 0f);
            }
        }
    }

    /// <summary>A grove of full-grown spruces at a quarter of their size.</summary>
    public sealed class MiniatureGrove : ForestAnomaly
    {
        public override string Name => "Miniature";

        public override void Emit(ForestPatch p)
        {
            DenseForest(p);
            float radius = p.Rng.Range(9f, 13f);
            p.RemoveWithin(p.Center, radius);
            p.Scatter(2.6f, 1f, pos =>
            {
                if ((pos - p.Center).sqrMagnitude < radius * radius * 0.8f) p.Add(Spruce, pos, 0.18f, 0.28f);
            }, 0.3f);
        }
    }

    /// <summary>One spruce more than twice the height of the others, alone in a glade.</summary>
    public sealed class GiantTree : ForestAnomaly
    {
        public override string Name => "Giant";

        public override void Emit(ForestPatch p)
        {
            DenseForest(p);
            p.RemoveWithin(p.Center, 14f);
            p.Add(TallSpruce, p.Center, 2.1f, 2.4f, p.VariantByHeight(TallSpruce, 1f));
            p.Scatter(5f, 0.35f, pos => { if ((pos - p.Center).sqrMagnitude < 150f) p.Add(Grass, pos); });
        }
    }

    /// <summary>The same quarter of forest repeated four times: the place was recorded twice.</summary>
    public sealed class RepeatedQuarter : ForestAnomaly
    {
        private readonly MixedForest _mixed = new();

        public override string Name => "Repeat";

        public override void Emit(ForestPatch p)
        {
            _mixed.Emit(p);
            float q = p.Size * 0.5f;
            var source = new List<ForestPlacement>();
            foreach (ForestPlacement i in p.Items)
                if (i.Position.x < p.Min.x + q && i.Position.y < p.Min.y + q) source.Add(i);
            p.Items.Clear();
            for (int ox = 0; ox < 2; ox++)
            for (int oy = 0; oy < 2; oy++)
                foreach (ForestPlacement i in source)
                {
                    ForestPlacement copy = i;
                    copy.Position += new Vector2(ox * q, oy * q);
                    p.Items.Add(copy);
                }
        }
    }

    /// <summary>The patch is mirrored across a line square to the track.</summary>
    public sealed class MirroredForest : ForestAnomaly
    {
        private readonly MixedForest _mixed = new();

        public override string Name => "Mirror";

        public override void Emit(ForestPatch p)
        {
            _mixed.Emit(p);
            Vector2 c = p.Center, along = p.Along;
            p.Items.RemoveAll(i => Vector2.Dot(i.Position - c, along) < 0f);
            int count = p.Items.Count;
            for (int k = 0; k < count; k++)
            {
                ForestPlacement copy = p.Items[k];
                float d = Vector2.Dot(copy.Position - c, along);
                copy.Position -= along * (2f * d);
                copy.Yaw = -copy.Yaw;
                p.Items.Add(copy);
            }
        }
    }

    /// <summary>A closed square of fence with no gate, around one stump.</summary>
    public sealed class FencedStump : ForestAnomaly
    {
        public override string Name => "FencedStump";

        public override void Emit(ForestPatch p)
        {
            DenseForest(p);
            const int perSide = 3;
            const float segment = 3f, half = perSide * segment * 0.5f;
            p.RemoveWithin(p.Center, half * 1.6f);
            float baseYaw = Mathf.Atan2(p.Along.x, p.Along.y) * Mathf.Rad2Deg;
            int variant = p.Rng.Range(0, 5);
            for (int side = 0; side < 4; side++)
            {
                float yaw = baseYaw + side * 90f;
                Vector2 dir = new(Mathf.Sin(yaw * Mathf.Deg2Rad), Mathf.Cos(yaw * Mathf.Deg2Rad));
                Vector2 normal = new(dir.y, -dir.x);
                for (int s = 0; s < perSide; s++)
                    p.Add(Fence, p.Center + normal * half + dir * ((s + 0.5f) * segment - half), 1f, 1f, variant, yaw + 90f);
            }
            p.Add(Stump, p.Center, 1f, 1f);
        }
    }

    /// <summary>Boulders in a straight line toward the track, sorted small to large.</summary>
    public sealed class RockLine : ForestAnomaly
    {
        public override string Name => "RockLine";

        public override void Emit(ForestPatch p)
        {
            DenseForest(p);
            Vector2 c = p.Center, along = p.Along;
            p.Items.RemoveAll(i => Mathf.Abs(Vector2.Dot(i.Position - c, along)) < 4f);
            int count = 7;
            for (int k = 0; k < count; k++)
            {
                float t = k / (count - 1f);
                ForestPiece piece = t < 0.4f ? Pebble : Rock;
                p.Add(piece, Local(p, 0f, (t - 0.5f) * p.Size * 0.85f), Mathf.Lerp(0.6f, 1.1f, t), Mathf.Lerp(0.6f, 1.1f, t), 0, 0f);
            }
        }
    }

    /// <summary>Young spruces on an Archimedean spiral.</summary>
    public sealed class SpiralGrove : ForestAnomaly
    {
        public override string Name => "Spiral";

        public override void Emit(ForestPatch p)
        {
            DenseForest(p);
            p.RemoveWithin(p.Center, 20f);
            float phase = p.Rng.Range(0f, Mathf.PI * 2f);
            // Constant 3 m arc steps, radius grows 4.5 m per turn.
            for (float a = 2f * Mathf.PI; ; a += 3f / (0.72f * a))
            {
                float r = 0.72f * a;
                if (r > 18f) break;
                p.Add(YoungSpruce, p.Center + new Vector2(Mathf.Cos(a + phase), Mathf.Sin(a + phase)) * r, 0.9f, 0.9f, 0, 0f);
            }
        }
    }
}
