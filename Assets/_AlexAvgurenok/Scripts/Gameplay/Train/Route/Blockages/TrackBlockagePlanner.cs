using System;
using System.Collections.Generic;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>One planned blockage of a leg, in route space (RailroadGenerator root frame).</summary>
    [Serializable]
    public struct TrackBlockagePlan
    {
        public TrackBlockageKind Kind;
        /// <summary>Pile: which mountain mesh. Wreck: 0 = nose ahead, 1 = nose back.</summary>
        public byte Variant;
        /// <summary>Leg progress 0..1 (tile resolution).</summary>
        public float Progress;
        /// <summary>Center on the rails, route space.</summary>
        public Vector3 Position;
        /// <summary>Track heading, route space, degrees.</summary>
        public float TrackYaw;
        /// <summary>Visual yaw on top of the track heading, degrees.</summary>
        public float VisualYaw;
        /// <summary>Per-blockage seed (inside loot, scale jitter).</summary>
        public uint Seed;
    }

    /// <summary>A straight track tile a blockage may sit on: its leg progress span and pose in route space.</summary>
    public readonly struct BlockageTileCandidate
    {
        public readonly float ProgressFrom, ProgressTo;
        public readonly Vector3 Center;
        public readonly Vector3 Forward;
        public readonly float Length;

        public BlockageTileCandidate(float progressFrom, float progressTo, Vector3 center, Vector3 forward, float length)
        {
            ProgressFrom = progressFrom; ProgressTo = progressTo; Center = center; Forward = forward; Length = length;
        }
    }

    /// <summary>
    /// Deterministic blockage roll of one leg (own RNG stream, so nothing else shifts). The roll draws a fixed number of
    /// values whatever the outcome; placement then snaps each wanted progress to a straight tile with ice on the right and
    /// land on the left (the wreck falls onto the lake). Pure: unit-testable without a scene.
    /// </summary>
    public static class TrackBlockagePlanner
    {
        public const string StreamPrefix = "Blockage.";
        public const int PileVariants = 3;

        /// <summary>How many blockages and of which kind a leg gets, with their wanted progress (sorted).</summary>
        public static List<(TrackBlockageKind Kind, float Progress, byte Variant, float VisualYaw, uint Seed)> Roll(
            TrackBlockageSO settings, int leg, DeterministicRNG rng)
        {
            var result = new List<(TrackBlockageKind, float, byte, float, uint)>(2);
            if (settings == null || leg < settings.FirstLeg) return result;

            // Fixed draw count: first/second chance, then per slot kind, progress, variant, yaw, seed.
            float first = rng.NextFloat(), second = rng.NextFloat();
            int count = first < settings.ChanceAt(leg) ? (second < settings.SecondChanceAt(leg) ? 2 : 1) : 0;
            Vector2 window = settings.ProgressWindow;
            float span = Mathf.Max(0f, window.y - window.x);
            float gap = Mathf.Min(settings.MinProgressGap, span * 0.5f);
            float previous = float.NegativeInfinity;
            for (int i = 0; i < 2; i++)
            {
                float kindRoll = rng.NextFloat(), progressRoll = rng.NextFloat(), variantRoll = rng.NextFloat(), yawRoll = rng.NextFloat();
                uint seed = rng.Nextuint();
                if (i >= count) continue;

                // Two blockages split the window: the first in its early part, the second at least `gap` later.
                float from = i == 0 ? window.x : Mathf.Max(window.x, previous + gap);
                float to = count == 2 && i == 0 ? window.y - gap : window.y;
                if (to < from) continue;
                float progress = Mathf.Lerp(from, to, progressRoll);
                previous = progress;

                TrackBlockageKind kind = kindRoll < settings.SnowPileShare ? TrackBlockageKind.SnowPile : TrackBlockageKind.Wreck;
                byte variant = kind == TrackBlockageKind.SnowPile
                    ? (byte)Mathf.Min(PileVariants - 1, Mathf.FloorToInt(variantRoll * PileVariants))
                    : (byte)(variantRoll < 0.5f ? 0 : 1);
                float yaw = kind == TrackBlockageKind.SnowPile ? yawRoll * 360f : (yawRoll - 0.5f) * 8f;
                result.Add((kind, progress, variant, yaw, seed));
            }
            return result;
        }

        /// <summary>
        /// Places the rolled blockages on the leg's straight tiles. <paramref name="isLand"/> is the route-space flat land test.
        /// A wanted progress snaps to the nearest valid point inside the window; one with no valid tile is dropped.
        /// </summary>
        public static List<TrackBlockagePlan> Place(TrackBlockageSO settings, int leg, DeterministicRNG rng,
            IReadOnlyList<BlockageTileCandidate> tiles, Func<Vector2, bool> isLand)
        {
            var plans = new List<TrackBlockagePlan>(2);
            var rolled = Roll(settings, leg, rng);
            if (rolled.Count == 0 || tiles == null) return plans;

            Vector2 window = settings.ProgressWindow;
            foreach ((TrackBlockageKind kind, float wanted, byte variant, float visualYaw, uint seed) in rolled)
            {
                bool found = false;
                float bestError = float.MaxValue;
                TrackBlockagePlan best = default;
                foreach (BlockageTileCandidate tile in tiles)
                {
                    float margin = Mathf.Min(settings.TileEndMargin, tile.Length * 0.5f);
                    float pFrom = Mathf.Lerp(tile.ProgressFrom, tile.ProgressTo, margin / tile.Length);
                    float pTo = Mathf.Lerp(tile.ProgressFrom, tile.ProgressTo, 1f - margin / tile.Length);
                    float lo = Mathf.Max(pFrom, window.x), hi = Mathf.Min(pTo, window.y);
                    if (hi < lo) continue;
                    float p = Mathf.Clamp(wanted, lo, hi);
                    float error = Mathf.Abs(p - wanted);
                    if (error >= bestError) continue;

                    float along = Mathf.InverseLerp(tile.ProgressFrom, tile.ProgressTo, p) * tile.Length - tile.Length * 0.5f;
                    Vector3 position = tile.Center + tile.Forward * along;
                    if (!SidesFit(position, tile.Forward, settings.SideProbe, isLand)) continue;
                    if (TooClose(plans, p, settings.MinProgressGap)) continue;

                    bestError = error;
                    found = true;
                    best = new TrackBlockagePlan
                    {
                        Kind = kind,
                        Variant = variant,
                        Progress = p,
                        Position = position,
                        TrackYaw = Mathf.Atan2(tile.Forward.x, tile.Forward.z) * Mathf.Rad2Deg,
                        VisualYaw = visualYaw,
                        Seed = seed,
                    };
                }
                if (found) plans.Add(best);
            }
            return plans;
        }

        /// <summary>Nearest valid point to <paramref name="wanted"/> on a straight tile inside <paramref name="window"/>.</summary>
        private static bool TrySnap(TrackBlockageSO settings, Vector2 window, IReadOnlyList<BlockageTileCandidate> tiles,
            Func<Vector2, bool> isLand, List<TrackBlockagePlan> taken, float wanted, out TrackBlockagePlan best)
        {
            best = default;
            bool found = false;
            float bestError = float.MaxValue;
            foreach (BlockageTileCandidate tile in tiles)
            {
                float margin = Mathf.Min(settings.TileEndMargin, tile.Length * 0.5f);
                float pFrom = Mathf.Lerp(tile.ProgressFrom, tile.ProgressTo, margin / tile.Length);
                float pTo = Mathf.Lerp(tile.ProgressFrom, tile.ProgressTo, 1f - margin / tile.Length);
                float lo = Mathf.Max(pFrom, window.x), hi = Mathf.Min(pTo, window.y);
                if (hi < lo) continue;
                float p = Mathf.Clamp(wanted, lo, hi);
                float error = Mathf.Abs(p - wanted);
                if (error >= bestError) continue;

                float along = Mathf.InverseLerp(tile.ProgressFrom, tile.ProgressTo, p) * tile.Length - tile.Length * 0.5f;
                Vector3 position = tile.Center + tile.Forward * along;
                if (!SidesFit(position, tile.Forward, settings.SideProbe, isLand)) continue;
                if (TooClose(taken, p, settings.MinProgressGap)) continue;

                bestError = error;
                found = true;
                best = new TrackBlockagePlan
                {
                    Progress = p,
                    Position = position,
                    TrackYaw = Mathf.Atan2(tile.Forward.x, tile.Forward.z) * Mathf.Rad2Deg,
                };
            }
            return found;
        }

        /// <summary>Ice on the right (the wreck falls there), land on the left (loot lies there).</summary>
        private static bool SidesFit(Vector3 position, Vector3 forward, float probe, Func<Vector2, bool> isLand)
        {
            if (isLand == null) return true;
            Vector3 right = new(forward.z, 0f, -forward.x);
            var p = new Vector2(position.x, position.z);
            var r = new Vector2(right.x, right.z);
            return !isLand(p + r * probe) && isLand(p - r * probe * 0.25f) && isLand(p - r * probe);
        }

        private static bool TooClose(List<TrackBlockagePlan> plans, float progress, float gap)
        {
            foreach (TrackBlockagePlan plan in plans)
                if (Mathf.Abs(plan.Progress - progress) < gap * 0.5f) return true;
            return false;
        }
    }
}
