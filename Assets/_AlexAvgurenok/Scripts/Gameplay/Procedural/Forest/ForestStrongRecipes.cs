using UnityEngine;
using static Avgurenok.Gameplay.ForestPiece;

namespace Avgurenok.Gameplay
{
    // ---------------------------------------------------------------- loud oddities (on top of a normal patch)

    /// <summary>Three to five identical trees in an exact line at equal steps.</summary>
    public sealed class TreeTriplet : IForestOddity
    {
        public string Name => "Triplet";

        public void Apply(ForestPatch p)
        {
            int index = TwinTrees.RandomTree(p);
            if (index < 0) return;
            ForestPlacement model = p.Items[index];
            float angle = p.Rng.Range(0f, Mathf.PI * 2f);
            var dir = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            int count = p.Rng.Range(3, 6);
            float step = p.Rng.Range(3f, 4.5f);
            p.RemoveWithin(model.Position + dir * (step * (count - 1) * 0.5f), step * count * 0.5f + 1f);
            for (int i = 0; i < count; i++)
            {
                ForestPlacement copy = model;
                copy.Position = model.Position + dir * (i * step);
                p.Items.Add(copy);
            }
        }
    }

    /// <summary>One tree frozen halfway through its fall, no stump, no broken trunk.</summary>
    public sealed class MidFall : IForestOddity
    {
        public string Name => "MidFall";

        public void Apply(ForestPatch p)
        {
            int index = TwinTrees.RandomTree(p);
            if (index < 0) return;
            ForestPlacement tree = p.Items[index];
            float angle = p.Rng.Range(0f, Mathf.PI * 2f);
            tree.Lean = p.Rng.Range(45f, 65f);
            tree.LeanDirection = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            p.Items[index] = tree;
        }
    }

    /// <summary>A log hangs in the air at head height.</summary>
    public sealed class FloatingLog : IForestOddity
    {
        public string Name => "FloatingLog";

        public void Apply(ForestPatch p)
        {
            Vector2 at = p.RandomPoint(8f);
            p.RemoveWithin(at, 7f, i => !ForestPatch.IsTree(i.Piece));
            int i = p.Add(Log, at, 1f, 1f);
            if (i < 0) return;
            ForestPlacement log = p.Items[i];
            log.Lift = p.Rng.Range(1.8f, 3.2f);
            p.Items[i] = log;
        }
    }

    /// <summary>A full-grown tree sunk to its crown: a spruce top the size of a bush.</summary>
    public sealed class SunkenTree : IForestOddity
    {
        public string Name => "SunkenTree";

        public void Apply(ForestPatch p)
        {
            int index = TwinTrees.RandomTree(p);
            if (index < 0) return;
            ForestPlacement tree = p.Items[index];
            tree.Lift = -p.HeightOf(tree) * p.Rng.Range(0.7f, 0.85f);
            p.Items[index] = tree;
        }
    }

    /// <summary>A pebble the size of a car.</summary>
    public sealed class GiantPebble : IForestOddity
    {
        public string Name => "GiantPebble";

        public void Apply(ForestPatch p)
        {
            Vector2 at = p.RandomPoint(8f);
            p.RemoveWithin(at, 5f);
            p.Add(Pebble, at, 5f, 7f);
        }
    }

    /// <summary>Stones stacked into a column, largest at the bottom.</summary>
    public sealed class Cairn : IForestOddity
    {
        public string Name => "Cairn";

        public void Apply(ForestPatch p)
        {
            Vector2 at = p.RandomPoint(6f);
            p.RemoveWithin(at, 3f);
            int count = p.Rng.Range(4, 7);
            float y = 0f;
            for (int k = 0; k < count; k++)
            {
                float scale = Mathf.Lerp(2.2f, 0.9f, k / (float)count);
                int i = p.Add(Pebble, at, scale, scale);
                if (i < 0) return;
                ForestPlacement stone = p.Items[i];
                stone.Lift = y;
                p.Items[i] = stone;
                y += p.HeightOf(stone) * 0.75f;
            }
        }
    }

    /// <summary>Logs laid like clock hands around one point.</summary>
    public sealed class LogStarSmall : IForestOddity
    {
        public string Name => "LogStar";

        public void Apply(ForestPatch p) => LogStar.Lay(p, p.RandomPoint(12f), p.Rng.Range(5, 8));
    }

    /// <summary>All trees of the patch snap onto one straight line across it.</summary>
    public sealed class ExactLine : IForestOddity
    {
        public string Name => "ExactLine";

        public void Apply(ForestPatch p)
        {
            Vector2 c = p.Center, along = p.Along;
            int k = 0;
            p.ForEachTree(t =>
            {
                // Every other tree moves onto the line, keeping its spot along the track.
                if (k++ % 2 == 1) return t;
                t.Position = c + along * Vector2.Dot(t.Position - c, along);
                return t;
            });
        }
    }

    // ---------------------------------------------------------------- deep anomalies (more)

    /// <summary>Forest in 10 m checker squares: dense, empty, dense, empty.</summary>
    public sealed class Checkerboard : ForestAnomaly
    {
        public override string Name => "Checker";

        public override void Emit(ForestPatch p)
        {
            p.Scatter(4f, 0.9f, pos => p.Add(Spruce, pos, 0.9f, 1.1f), 0.3f);
            Vector2 c = p.Center, along = p.Along, across = new(-p.Along.y, p.Along.x);
            const float cell = 10f;
            p.Items.RemoveAll(i =>
            {
                Vector2 d = i.Position - c;
                int a = Mathf.FloorToInt(Vector2.Dot(d, along) / cell), b = Mathf.FloorToInt(Vector2.Dot(d, across) / cell);
                return ((a + b) & 1) == 0;
            });
        }
    }

    /// <summary>A wall of trunks 1.5 m apart, straight across the patch.</summary>
    public sealed class Palisade : ForestAnomaly
    {
        public override string Name => "Palisade";

        public override void Emit(ForestPatch p)
        {
            DenseForest(p);
            Vector2 c = p.Center, along = p.Along;
            p.Items.RemoveAll(i => Mathf.Abs(Vector2.Dot(i.Position - c, along)) < 5f);
            int variant = p.Rng.Range(0, 8);
            for (float b = -p.Size * 0.5f + 1f; b < p.Size * 0.5f; b += 1.5f)
                p.Add(TallSpruce, Local(p, 0f, b), 1f, 1f, variant, 0f);
        }
    }

    /// <summary>Same species, size grows smoothly from a quarter to double across the patch.</summary>
    public sealed class ScaleGradient : ForestAnomaly
    {
        public override string Name => "ScaleGradient";

        public override void Emit(ForestPatch p)
        {
            int variant = p.Rng.Range(0, 8);
            Vector2 along = p.Along;
            p.Scatter(7f, 0.9f, pos =>
            {
                float t = Mathf.Clamp01(Vector2.Dot(pos - p.Center, along) / p.Size + 0.5f);
                int i = p.Add(Spruce, pos, 1f, 1f, variant, 0f);
                ForestPlacement tree = p.Items[i];
                tree.Scale = Mathf.Lerp(0.25f, 2f, t);
                p.Items[i] = tree;
            }, 0.2f);
        }
    }

    /// <summary>Big star of logs in a clearing.</summary>
    public sealed class LogStar : ForestAnomaly
    {
        public override string Name => "LogStarBig";

        public override void Emit(ForestPatch p)
        {
            DenseForest(p);
            p.RemoveWithin(p.Center, 16f);
            Lay(p, p.Center, 12);
        }

        public static void Lay(ForestPatch p, Vector2 center, int count)
        {
            p.RemoveWithin(center, 8f);
            int variant = p.Rng.Range(0, 2);
            for (int k = 0; k < count; k++)
            {
                float yaw = k * 360f / count;
                Vector2 dir = new(Mathf.Sin(yaw * Mathf.Deg2Rad), Mathf.Cos(yaw * Mathf.Deg2Rad));
                // Log_02 is a 13.6 m straight trunk along X: turn it so it points out of the center.
                p.Add(Log, center + dir * 7.5f, 1f, 1f, 1 + variant, yaw + 90f);
            }
        }
    }

    /// <summary>Felled plantation: identical stumps on an exact grid.</summary>
    public sealed class StumpPlantation : ForestAnomaly
    {
        public override string Name => "StumpGrid";

        public override void Emit(ForestPatch p)
        {
            int variant = p.Rng.Range(0, 2);
            float half = p.Size * 0.5f - 3f, yaw = p.Rng.Range(0f, 360f);
            for (float a = -half; a <= half; a += 6f)
            for (float b = -half; b <= half; b += 6f)
                p.Add(Stump, Local(p, a, b), 0.8f, 0.8f, variant, yaw);
            p.Scatter(9f, 0.2f, pos => p.Add(Grass, pos));
        }
    }

    // ---------------------------------------------------------------- far anomalies (edge of the map)

    /// <summary>Trees hang upside down, crowns in the snow, roots to the sky.</summary>
    public sealed class InvertedGrove : ForestAnomaly
    {
        public override string Name => "Inverted";

        public override void Emit(ForestPatch p)
        {
            DenseForest(p);
            p.ForEachTree(t =>
            {
                t.Lean = 180f;
                t.LeanDirection = Vector2.up;
                t.Lift = p.HeightOf(t);
                return t;
            });
        }
    }

    /// <summary>The whole stand floats a few meters up, on one gentle wave.</summary>
    public sealed class FloatingForest : ForestAnomaly
    {
        public override string Name => "Floating";

        public override void Emit(ForestPatch p)
        {
            DenseForest(p);
            float phase = p.Rng.Range(0f, 6.3f);
            p.Items.RemoveAll(i => !ForestPatch.IsTree(i.Piece));
            p.ForEachTree(t =>
            {
                Vector2 d = t.Position - p.Center;
                t.Lift = 3.5f + 2.5f * Mathf.Sin(d.x * 0.12f + phase) * Mathf.Cos(d.y * 0.1f);
                return t;
            });
        }
    }

    /// <summary>A forest sunk to its crowns: a field of spruce tops.</summary>
    public sealed class SunkenForest : ForestAnomaly
    {
        public override string Name => "Sunken";

        public override void Emit(ForestPatch p)
        {
            p.Scatter(6f, 0.85f, pos => p.Add(p.Pick((Spruce, 3f), (TallSpruce, 1f)), pos));
            p.ForEachTree(t =>
            {
                t.Lift = -p.HeightOf(t) * 0.8f;
                return t;
            });
        }
    }

    /// <summary>Every tree lies flat, all crowns pointing at the track.</summary>
    public sealed class FallenForest : ForestAnomaly
    {
        public override string Name => "Fallen";

        public override void Emit(ForestPatch p)
        {
            DenseForest(p);
            Vector2 toward = p.Across;
            p.ForEachTree(t =>
            {
                t.Lean = 88f;
                t.LeanDirection = toward;
                t.Lift = 0.4f;
                return t;
            });
        }
    }

    /// <summary>Grass taller than a man, no trees.</summary>
    public sealed class GiantMeadow : ForestAnomaly
    {
        public override string Name => "GiantGrass";

        public override void Emit(ForestPatch p) => p.Scatter(5f, 0.8f, pos => p.Add(Grass, pos, 3.5f, 5f), 0.35f);
    }

    /// <summary>Half the stand caught mid-fall in the same direction, the rest upright.</summary>
    public sealed class FrozenFall : ForestAnomaly
    {
        public override string Name => "FrozenFall";

        public override void Emit(ForestPatch p)
        {
            DenseForest(p);
            float angle = p.Rng.Range(0f, Mathf.PI * 2f);
            var dir = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            int k = 0;
            p.ForEachTree(t =>
            {
                if (k++ % 2 == 0) { t.Lean = 30f + (k % 5) * 8f; t.LeanDirection = dir; }
                return t;
            });
        }
    }

    /// <summary>Trees standing on top of trees.</summary>
    public sealed class StackedTrees : ForestAnomaly
    {
        public override string Name => "Stacked";

        public override void Emit(ForestPatch p)
        {
            p.Scatter(9f, 0.8f, pos => p.Add(Spruce, pos, 0.9f, 1.1f));
            int count = p.Items.Count;
            for (int k = 0; k < count; k++)
            {
                if (k % 2 == 1) continue;
                ForestPlacement top = p.Items[k];
                top.Lift = p.HeightOf(top) * 0.92f;
                top.Yaw += 180f;
                p.Items.Add(top);
            }
        }
    }
}
