using System;
using System.Collections.Generic;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>One object to spawn, in route space (y = 0 is the land top).</summary>
    public struct ForestPlacement
    {
        public ForestPiece Piece;
        public int Variant;
        public Vector2 Position;
        public float Yaw;
        public float Scale;
        /// <summary>Lean in degrees toward LeanDirection (route XZ); 0 = upright.</summary>
        public float Lean;
        public Vector2 LeanDirection;
        /// <summary>Height above the land top, m (negative = sunk into the snow).</summary>
        public float Lift;

        public Quaternion Rotation
        {
            get
            {
                Quaternion yaw = Quaternion.Euler(0f, Yaw, 0f);
                if (Lean == 0f) return yaw;
                var axis = new Vector3(LeanDirection.y, 0f, -LeanDirection.x);
                return Quaternion.AngleAxis(Lean, axis) * yaw;
            }
        }
    }

    /// <summary>
    /// Scratch space of one scatter patch: square of PatchSize in route space, its RNG, the track at its center and
    /// the objects recipes emit. Recipes only emit; ForestLayout filters against land, track and stations afterwards.
    /// </summary>
    public sealed class ForestPatch
    {
        public readonly List<ForestPlacement> Items = new();

        public ForestKitSO Kit { get; private set; }
        public DeterministicRNG Rng { get; private set; }
        public Vector2 Min { get; private set; }
        public float Size { get; private set; }
        public TrackHit Track { get; private set; }
        public float Density { get; private set; }

        public Vector2 Center => Min + new Vector2(Size, Size) * 0.5f;
        /// <summary>Track direction at the patch: anomalies align to the line, as if planted by it.</summary>
        public Vector2 Along => Track.Tangent;
        public Vector2 Across => Track.TowardTrack;

        public void Reset(ForestKitSO kit, DeterministicRNG rng, Vector2 min, float size, TrackHit track)
        {
            Items.Clear();
            Kit = kit;
            Rng = rng;
            Min = min;
            Size = size;
            Track = track;
            Density = kit.Density;
        }

        public bool Contains(Vector2 p) => p.x >= Min.x && p.y >= Min.y && p.x < Min.x + Size && p.y < Min.y + Size;

        public static bool IsTree(ForestPiece piece) => piece is ForestPiece.Spruce or ForestPiece.YoungSpruce
            or ForestPiece.TallSpruce or ForestPiece.Birch or ForestPiece.YoungBirch;

        /// <summary>Adds a random variant of the piece; returns its index in Items, -1 if the kit has none.</summary>
        public int Add(ForestPiece piece, Vector2 position, float scaleMin = 0.85f, float scaleMax = 1.15f, int variant = -1, float yaw = float.NaN)
        {
            ForestPrefab[] prefabs = Kit.Get(piece);
            if (prefabs.Length == 0) return -1;
            Items.Add(new ForestPlacement
            {
                Piece = piece,
                Variant = variant >= 0 ? Mathf.Min(variant, prefabs.Length - 1) : Rng.Range(0, prefabs.Length),
                Position = position,
                Yaw = float.IsNaN(yaw) ? Rng.Range(0f, 360f) : yaw,
                Scale = Rng.Range(scaleMin, scaleMax),
            });
            return Items.Count - 1;
        }

        /// <summary>Jittered grid over the patch: each node passes with chance (times Density) and calls emit.</summary>
        public void Scatter(float spacing, float chance, Action<Vector2> emit, float jitter = 0.45f)
        {
            int n = Mathf.Max(1, Mathf.RoundToInt(Size / spacing));
            float step = Size / n;
            float p = Mathf.Clamp01(chance * Density);
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float jx = Rng.Range(-jitter, jitter), jy = Rng.Range(-jitter, jitter);
                if (Rng.NextFloat() >= p) continue;
                emit(Min + new Vector2((x + 0.5f + jx) * step, (y + 0.5f + jy) * step));
            }
        }

        /// <summary>Random point inside the patch, keeping margin m from its edges.</summary>
        public Vector2 RandomPoint(float margin = 2f) =>
            Min + new Vector2(Rng.Range(margin, Size - margin), Rng.Range(margin, Size - margin));

        /// <summary>Picks a piece from (piece, weight) pairs.</summary>
        public ForestPiece Pick(params (ForestPiece piece, float weight)[] table)
        {
            float total = 0f;
            foreach (var e in table) total += e.weight;
            float r = Rng.NextFloat() * total;
            foreach (var e in table)
            {
                r -= e.weight;
                if (r < 0f) return e.piece;
            }
            return table[^1].piece;
        }

        /// <summary>Variant index of the piece sorted by height: t 0 = lowest, 1 = tallest.</summary>
        public int VariantByHeight(ForestPiece piece, float t)
        {
            ForestPrefab[] prefabs = Kit.Get(piece);
            if (prefabs.Length == 0) return 0;
            var order = new int[prefabs.Length];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            Array.Sort(order, (a, b) => prefabs[a].Height.CompareTo(prefabs[b].Height));
            return order[Mathf.Clamp(Mathf.FloorToInt(t * prefabs.Length), 0, prefabs.Length - 1)];
        }

        /// <summary>Scaled height of a placed object, m.</summary>
        public float HeightOf(ForestPlacement item)
        {
            ForestPrefab[] prefabs = Kit.Get(item.Piece);
            return prefabs.Length == 0 ? 0f : prefabs[Mathf.Min(item.Variant, prefabs.Length - 1)].Height * item.Scale;
        }

        /// <summary>Applies a change to every tree of the patch.</summary>
        public void ForEachTree(System.Func<ForestPlacement, ForestPlacement> change)
        {
            for (int i = 0; i < Items.Count; i++)
                if (IsTree(Items[i].Piece)) Items[i] = change(Items[i]);
        }

        public void RemoveWithin(Vector2 center, float radius, Predicate<ForestPlacement> keep = null)
        {
            float r2 = radius * radius;
            Items.RemoveAll(i => (i.Position - center).sqrMagnitude < r2 && (keep == null || !keep(i)));
        }
    }
}
