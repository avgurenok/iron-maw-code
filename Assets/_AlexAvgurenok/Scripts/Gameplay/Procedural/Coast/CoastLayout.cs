using System;
using System.Collections.Generic;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Shore and lake shape: land strip along the track, frozen lake everywhere else.</summary>
    [Serializable]
    public struct CoastSettings
    {
        [Header("Shore Geometry")]
        [Tooltip("Land past the rail centerline on the lake side, m. The right shore runs this far from the rails.")]
        [Range(3f, 40f)] public float ShoreOffset;
        [Tooltip("Horizontal run of the bank slope from land down to the ice, m. Keep the slope walkable: " +
                 "atan(LakeDepth / BankWidth) under the player's slope limit, or players get stuck on the ice.")]
        [Range(0.5f, 30f)] public float BankWidth;
        [Tooltip("Ice surface below track level, m.")]
        [Range(0.5f, 20f)] public float LakeDepth;
        [Tooltip("Segments per rounded shore corner (quarter circle).")]
        [Range(4, 32)] public int ArcSegments;

        [Header("Left Land")]
        [Tooltip("Fewest full land tiles between the track and the left shore tile (the shore tile is about half land).")]
        [Range(0, 6)] public int MinLeftTiles;
        [Tooltip("Most full land tiles between the track and the left shore tile.")]
        [Range(0, 6)] public int MaxLeftTiles;
        [Tooltip("Rows between left width noise knots; larger = longer, calmer shore stretches.")]
        [Range(1, 12)] public int LeftNoiseRows;
        [Tooltip("Rows the left shore keeps its position after the track turns right, before following it.")]
        [Range(0, 4)] public int LeftTurnLagRows;
        [Tooltip("Max tiles the left shore shifts sideways per row. 1 = 45 degree staircase, smoothed by the round corners.")]
        [Range(1, 4)] public int LeftMaxShiftPerRow;

        [Header("Right Shore")]
        [Tooltip("Chance that a left-then-right jog of the track gets land on its lake side instead of a cut rail tile, " +
                 "so the shore doesn't copy every zigzag of the rails.")]
        [Range(0f, 1f)] public float JogFillChance;

        [Header("Tutorial Leg")]
        [Tooltip("Leg 0 (tutorial) gets the least left land: the track tile plus a thin bank in the next tile, ~1.1 tiles " +
                 "wide in all. Station 0 and 1 rows use the thin bank too; the change to normal land sits behind station 1.")]
        public bool NarrowFirstLeg;
        [Tooltip("On the tutorial leg the tile left of the track tile is only a thin bank: land this wide (m) along its " +
                 "edge with the track tile, the rest is lake.")]
        [Range(5f, 90f)] public float NarrowShoreWidth;
        [Tooltip("Leg 0 track tiles are trimmed: land only this wide (m) from the right shore to a cut line on the left, " +
                 "then a bank. Station rows keep their full tile. 0 = 60.")]
        [Range(0f, 100f)] public float NarrowLandWidth;

        public float TrimWidth => NarrowLandWidth > 0f ? NarrowLandWidth : 60f;

        public static CoastSettings Default => new()
        {
            ShoreOffset = 9f,
            BankWidth = 5f,
            LakeDepth = 2.5f,
            ArcSegments = 16,
            MinLeftTiles = 0,
            MaxLeftTiles = 2,
            LeftNoiseRows = 3,
            LeftTurnLagRows = 1,
            LeftMaxShiftPerRow = 1,
            JogFillChance = 0.5f,
            NarrowFirstLeg = true,
            NarrowShoreWidth = 20f,
            NarrowLandWidth = 60f,
        };
    }

    /// <summary>Track occupancy of one grid row, as the coast needs it.</summary>
    public readonly struct CoastTrackRow
    {
        public readonly bool HasTrack;
        public readonly int MinX;
        public readonly int MaxX;
        /// <summary>Column where the track enters this row heading forward (crosses the row's bottom grid line).</summary>
        public readonly int EntryX;
        /// <summary>Extra land on the bottom grid line of this row up to this column (jog fill); int.MinValue = none.</summary>
        public readonly int FillToX;

        public CoastTrackRow(int minX, int maxX, int entryX, int fillToX)
        {
            HasTrack = true;
            MinX = minX;
            MaxX = maxX;
            EntryX = entryX;
            FillToX = fillToX;
        }
    }

    /// <summary>
    /// Pure land/lake mask on the tile grid (no Unity objects), deterministic from the seed.
    /// Land is decided per grid CORNER: on grid line cy (between rows cy-1 and cy) corners L(cy) &lt; cx &lt;= R(cy) are land.
    /// R follows the track crossing, so the right shore traces the rails (rail centerline = rounded marching-squares contour),
    /// stations included: their facades stand in the ice like dams. L is the noisy left shore, kept 1-Lipschitz over rows so it bends smoothly after turns.
    /// Corner cx sits at x = (cx - 0.5) * tile, line cy at z = cy * tile (route space). Cell (x, y) has corners x, x+1 on lines y, y+1.
    /// </summary>
    public sealed class CoastLayout
    {
        public const int BL = 1, BR = 2, TR = 4, TL = 8;

        private const string WidthStream = "Coast.LeftWidth";
        // Farthest row whose target can still pull a line's left shore (track drift + noise + station widening).
        private const int EnvelopeRows = 16;

        private readonly CoastSettings _settings;
        private readonly RNGManager _rng;
        private readonly Func<int, CoastTrackRow> _rowSource;
        private readonly Func<int, bool> _isNarrowLine;
        private readonly Dictionary<int, CoastTrackRow> _rows = new();
        private readonly Dictionary<int, int> _targets = new();
        private readonly Dictionary<int, (int left, int right)> _lines = new();

        /// <param name="isNarrowLine">Grid lines whose left land is the minimum: the track tile plus one shore tile.</param>
        public CoastLayout(CoastSettings settings, RNGManager rng, Func<int, CoastTrackRow> rowSource, Func<int, bool> isNarrowLine = null)
        {
            _settings = settings;
            _rng = rng;
            _rowSource = rowSource;
            _isNarrowLine = isNarrowLine;
        }

        public bool IsLand(int cx, int cy)
        {
            (int left, int right) = Line(cy);
            return cx > left && cx <= right;
        }

        /// <summary>BL | BR | TR | TL bits of land corners of cell (x, y).</summary>
        public int CellMask(int x, int y)
        {
            int mask = 0;
            if (IsLand(x, y)) mask |= BL;
            if (IsLand(x + 1, y)) mask |= BR;
            if (IsLand(x + 1, y + 1)) mask |= TR;
            if (IsLand(x, y + 1)) mask |= TL;
            return mask;
        }

        /// <summary>Cell columns of row y that may hold land; outside it the row is lake.</summary>
        public bool TryGetCellRange(int y, out int minX, out int maxX)
        {
            (int l0, int r0) = Line(y);
            (int l1, int r1) = Line(y + 1);
            bool any0 = r0 > l0, any1 = r1 > l1;
            minX = Mathf.Min(any0 ? l0 : int.MaxValue, any1 ? l1 : int.MaxValue);
            maxX = Mathf.Max(any0 ? r0 : int.MinValue, any1 ? r1 : int.MinValue);
            return any0 || any1;
        }

        private (int left, int right) Line(int cy)
        {
            if (_lines.TryGetValue(cy, out (int, int) cached)) return cached;
            (int, int) line = cy < 0 ? (0, 0) : (LeftShore(cy), RightShore(cy));
            _lines[cy] = line;
            return line;
        }

        private CoastTrackRow Row(int y)
        {
            if (y < 0) return default;
            if (!_rows.TryGetValue(y, out CoastTrackRow row))
            {
                row = _rowSource(y);
                _rows[y] = row;
            }
            return row;
        }

        private int RightShore(int cy)
        {
            CoastTrackRow above = Row(cy);
            CoastTrackRow below = Row(cy - 1);
            int right = above.HasTrack ? above.EntryX : below.MaxX;
            if (above.HasTrack && above.FillToX != int.MinValue) right = Mathf.Max(right, above.FillToX);
            return right;
        }

        /// <summary>Lower 1-Lipschitz envelope of the targets: the shore starts bending before a left turn and lags after a right one.</summary>
        private int LeftShore(int cy)
        {
            // Tutorial lines are exact: wider neighbours must not pull land back in.
            if (_isNarrowLine != null && _isNarrowLine(cy)) return Target(cy);
            int shift = Mathf.Max(1, _settings.LeftMaxShiftPerRow);
            int left = int.MaxValue;
            for (int k = Mathf.Max(0, cy - EnvelopeRows); k <= cy + EnvelopeRows; k++)
                left = Mathf.Min(left, Target(k) + Mathf.Abs(k - cy) * shift);
            return left;
        }

        /// <summary>Wanted left shore of line k: left of every track tile touching it (plus lag rows behind), minus noisy width.</summary>
        private int Target(int k)
        {
            if (_targets.TryGetValue(k, out int cached)) return cached;

            int minTrack = int.MaxValue;
            // Tutorial lines take no lag: it would keep a full land tile on the outside of a right turn.
            int lag = _isNarrowLine != null && _isNarrowLine(k) ? 0 : Mathf.Max(0, _settings.LeftTurnLagRows);
            for (int y = k - 1 - lag; y <= k; y++)
            {
                CoastTrackRow row = Row(y);
                if (row.HasTrack) minTrack = Mathf.Min(minTrack, row.MinX);
            }
            if (minTrack == int.MaxValue) minTrack = Row(k).MinX;

            int target = minTrack - 1 - LeftWidth(k);
            _targets[k] = target;
            return target;
        }

        private int LeftWidth(int k)
        {
            if (_isNarrowLine != null && _isNarrowLine(k)) return 0;
            int min = Mathf.Max(0, _settings.MinLeftTiles);
            int max = Mathf.Max(min, _settings.MaxLeftTiles);
            if (max == min) return min;

            int period = Mathf.Max(1, _settings.LeftNoiseRows);
            int knot = Mathf.FloorToInt((float)k / period);
            float t = (k - knot * period) / (float)period;
            float a = Knot(knot), b = Knot(knot + 1);
            return Mathf.RoundToInt(Mathf.Lerp(min, max, Mathf.Lerp(a, b, t)));
        }

        private float Knot(int index) => _rng.CreateForObject(WidthStream, (ulong)(uint)index).NextFloat();
    }
}
