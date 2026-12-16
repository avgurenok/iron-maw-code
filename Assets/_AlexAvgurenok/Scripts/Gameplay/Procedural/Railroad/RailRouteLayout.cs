using System;
using System.Collections.Generic;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Pure route layout on the tile grid (cells, headings, tile kinds; no Unity objects), deterministic from the RNG.
    /// Grid is in route space: X right of the train, Y forward. Headings are only Forward/Right/Left, never back,
    /// so Y never decreases and side runs stay in one row: the route cannot cross itself.
    /// </summary>
    public static class RailRouteLayout
    {
        public enum Heading : byte { Forward, Right, Left }

        [Serializable]
        public struct Settings
        {
            [Tooltip("Target route length, m. Tiles are added until it is reached. " +
                     "RailroadGenerator overrides it per leg (LegSchedule), so it is unused here.")]
            public float TargetLengthMeters;
            [Tooltip("Straight tiles at the start (station departure). Use >= 2, otherwise the ground at the " +
                     "station front facade gets wider than the facade itself.")]
            [Min(1)] public int LeadStraightTiles;
            [Tooltip("Straight tiles at the end (approach to the next station). Use >= 2: the gate opens " +
                     "on the approach and the train needs a straight.")]
            [Min(1)] public int TailStraightTiles;
            [Tooltip("Minimum straight tiles between two turns (0 = back-to-back S-curves allowed).")]
            [Min(0)] public int MinStraightBetweenTurns;
            [Tooltip("Chance to turn off the forward heading on each tile.")]
            [Range(0f, 1f)] public float TurnChance;
            [Tooltip("Maximum consecutive sideways straight tiles (turns excluded).")]
            [Min(0)] public int MaxSideRunTiles;
            [Tooltip("How far (in tiles) the route may drift sideways from the start axis.")]
            [Min(1)] public int MaxLateralTiles;

            public static Settings Default => new()
            {
                TargetLengthMeters = 7000f,
                LeadStraightTiles = 2,
                TailStraightTiles = 2,
                MinStraightBetweenTurns = 1,
                TurnChance = 0.35f,
                MaxSideRunTiles = 2,
                MaxLateralTiles = 4,
            };
        }

        public readonly struct Placement
        {
            public readonly Vector2Int Cell;
            /// <summary>Heading with which the train ENTERS the tile.</summary>
            public readonly Heading EntryHeading;
            public readonly RailTileKind Kind;

            public Placement(Vector2Int cell, Heading entryHeading, RailTileKind kind)
            {
                Cell = cell;
                EntryHeading = entryHeading;
                Kind = kind;
            }
        }

        public static List<Placement> Build(Settings settings, Func<RailTileKind, float> lengthOf, DeterministicRNG rng)
            => Build(settings, lengthOf, rng, Vector2Int.zero, settings.TargetLengthMeters);

        /// <summary>
        /// One leg: starts at startCell heading Forward and ends heading Forward after at least TailStraightTiles,
        /// so the next forward cell is the station. Cell X is global, so a chain of legs never drifts sideways forever.
        /// </summary>
        public static List<Placement> Build(Settings settings, Func<RailTileKind, float> lengthOf, DeterministicRNG rng,
                                            Vector2Int startCell, float targetLengthMeters)
        {
            settings.TargetLengthMeters = targetLengthMeters;
            var result = new List<Placement>();
            Vector2Int cell = startCell;
            Heading heading = Heading.Forward;
            float length = 0f;
            int straightsSinceTurn = settings.MinStraightBetweenTurns;
            int sideRun = 0;
            int lead = Mathf.Max(1, settings.LeadStraightTiles);

            while (true)
            {
                bool reachedTarget = length >= settings.TargetLengthMeters;

                RailTileKind kind = result.Count < lead || (reachedTarget && heading == Heading.Forward)
                    ? RailTileKind.Straight
                    : ChooseKind(settings, heading, cell.x, straightsSinceTurn, sideRun, reachedTarget, rng);

                result.Add(new Placement(cell, heading, kind));
                length += lengthOf(kind);

                if (kind == RailTileKind.Straight)
                {
                    straightsSinceTurn++;
                    if (heading != Heading.Forward) sideRun++;
                }
                else
                {
                    straightsSinceTurn = 0;
                    sideRun = 0;
                    heading = Turn(heading, kind);
                }

                cell += Step(heading);

                if (length >= settings.TargetLengthMeters && heading == Heading.Forward
                    && TailCount(result) >= settings.TailStraightTiles)
                    break;

                if (result.Count > 10000)
                    throw new InvalidOperationException("[RailRouteLayout] Runaway layout — check settings.");
            }

            return result;
        }

        private static RailTileKind ChooseKind(Settings s, Heading heading, int lateral, int straightsSinceTurn, int sideRun, bool reachedTarget, DeterministicRNG rng)
        {
            bool turnAllowed = straightsSinceTurn >= s.MinStraightBetweenTurns;

            if (heading == Heading.Forward)
            {
                if (reachedTarget || !turnAllowed || rng.NextFloat() >= s.TurnChance)
                    return RailTileKind.Straight;

                // Bias back toward the start axis; at the corridor edge only inward turns are allowed.
                bool canGoRight = lateral < s.MaxLateralTiles;
                bool canGoLeft = lateral > -s.MaxLateralTiles;
                bool goRight = canGoRight && (!canGoLeft || rng.NextFloat() < 0.5f - lateral * 0.12f);
                return goRight ? RailTileKind.TurnRight : RailTileKind.TurnLeft;
            }

            // Heading sideways: the only legal turn is back to Forward.
            int nextLateral = lateral + (heading == Heading.Right ? 1 : -1);
            bool mustReturn = reachedTarget || sideRun >= s.MaxSideRunTiles || Mathf.Abs(nextLateral) > s.MaxLateralTiles;
            bool wantsReturn = turnAllowed && (mustReturn || rng.NextFloat() < 0.5f);

            if (!wantsReturn) return RailTileKind.Straight;
            // Right -> Forward is a left turn; Left -> Forward is a right turn.
            return heading == Heading.Right ? RailTileKind.TurnLeft : RailTileKind.TurnRight;
        }

        private static int TailCount(List<Placement> placements)
        {
            int count = 0;
            for (int i = placements.Count - 1;
                 i >= 0 && placements[i].Kind == RailTileKind.Straight && placements[i].EntryHeading == Heading.Forward;
                 i--)
                count++;
            return count;
        }

        public static Heading Turn(Heading heading, RailTileKind kind) => (heading, kind) switch
        {
            (_, RailTileKind.Straight) => heading,
            (Heading.Forward, RailTileKind.TurnRight) => Heading.Right,
            (Heading.Forward, RailTileKind.TurnLeft) => Heading.Left,
            (Heading.Right, RailTileKind.TurnLeft) => Heading.Forward,
            (Heading.Left, RailTileKind.TurnRight) => Heading.Forward,
            _ => throw new InvalidOperationException($"[RailRouteLayout] Illegal turn {kind} while heading {heading} (would point backwards)."),
        };

        public static Vector2Int Step(Heading heading) => heading switch
        {
            Heading.Right => Vector2Int.right,
            Heading.Left => Vector2Int.left,
            _ => Vector2Int.up,
        };

        /// <summary>Tile yaw so its local +Z faces the entry heading.</summary>
        public static float YawDegrees(Heading heading) => heading switch
        {
            Heading.Right => 90f,
            Heading.Left => -90f,
            _ => 0f,
        };
    }
}
