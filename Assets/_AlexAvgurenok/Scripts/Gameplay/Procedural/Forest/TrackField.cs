using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Nearest track point to a route-space position.</summary>
    public readonly struct TrackHit
    {
        /// <summary>Distance to the centerline, + = left of travel (land side), - = right (lake side).</summary>
        public readonly float Signed;
        /// <summary>Travel direction at the nearest point (route XZ, unit).</summary>
        public readonly Vector2 Tangent;

        public TrackHit(float signed, Vector2 tangent) { Signed = signed; Tangent = tangent; }

        public float Distance => Mathf.Abs(Signed);
        /// <summary>Unit vector from the position toward the track.</summary>
        public Vector2 TowardTrack => Signed >= 0f ? new Vector2(Tangent.y, -Tangent.x) : new Vector2(-Tangent.y, Tangent.x);
    }

    /// <summary>
    /// Exact distance to the rail centerline from the grid of track tiles (straight = tile axis, turn = quarter arc of
    /// radius TileSize/2 about a tile corner, the RailTile geometry). Pure data, filled as chain slots are planned.
    /// </summary>
    public sealed class TrackField
    {
        private readonly struct Cell
        {
            public readonly RailTileKind Kind;
            public readonly RailRouteLayout.Heading Heading;
            public Cell(RailTileKind kind, RailRouteLayout.Heading heading) { Kind = kind; Heading = heading; }
        }

        private readonly Dictionary<Vector2Int, Cell> _cells = new();
        private readonly float _size;

        public TrackField(float tileSize) => _size = tileSize;

        public void Add(Vector2Int cell, RailTileKind kind, RailRouteLayout.Heading heading) => _cells[cell] = new Cell(kind, heading);

        public void Clear() => _cells.Clear();

        /// <summary>Nearest centerline point within reach tiles of the position's cell (reach 1 covers 100-300 m).</summary>
        public bool TryNearest(Vector2 p, int reach, out TrackHit hit)
        {
            int cx = Mathf.RoundToInt(p.x / _size), cy = Mathf.FloorToInt(p.y / _size);
            float best = float.MaxValue;
            hit = default;
            for (int y = cy - reach; y <= cy + reach; y++)
            for (int x = cx - reach; x <= cx + reach; x++)
            {
                var key = new Vector2Int(x, y);
                if (!_cells.TryGetValue(key, out Cell cell)) continue;
                TrackHit h = Query(key, cell, p);
                if (h.Distance < best) { best = h.Distance; hit = h; }
            }
            return best < float.MaxValue;
        }

        private TrackHit Query(Vector2Int key, Cell cell, Vector2 p)
        {
            float h = _size * 0.5f;
            var center = new Vector2(key.x * _size, key.y * _size + h);
            // Tile local: entry at (0,-h) heading +Z; the yaw turns local +Z into the entry heading.
            float yaw = RailRouteLayout.YawDegrees(cell.Heading) * Mathf.Deg2Rad;
            float cos = Mathf.Cos(yaw), sin = Mathf.Sin(yaw);
            Vector2 d = p - center;
            var l = new Vector2(d.x * cos - d.y * sin, d.x * sin + d.y * cos);

            Vector2 tangentLocal;
            float signedLeft;
            switch (cell.Kind)
            {
                case RailTileKind.TurnLeft:
                case RailTileKind.TurnRight:
                {
                    bool left = cell.Kind == RailTileKind.TurnLeft;
                    var c = new Vector2(left ? -h : h, -h);
                    Vector2 r = l - c;
                    // Quarter arc lies in the quadrant facing the tile center.
                    bool inQuadrant = r.y >= 0f && (left ? r.x >= 0f : r.x <= 0f);
                    if (inQuadrant && r.sqrMagnitude > 1e-6f)
                    {
                        float radius = r.magnitude;
                        signedLeft = left ? h - radius : radius - h;
                        Vector2 radial = r / radius;
                        tangentLocal = left ? new Vector2(-radial.y, radial.x) : new Vector2(radial.y, -radial.x);
                    }
                    else
                    {
                        // Past the arc ends: distance to the nearer end, sign from that end's tangent.
                        Vector2 entry = new(0f, -h), exit = new(left ? -h : h, 0f);
                        bool atEntry = (l - entry).sqrMagnitude <= (l - exit).sqrMagnitude;
                        Vector2 end = atEntry ? entry : exit;
                        tangentLocal = atEntry ? Vector2.up : new Vector2(left ? -1f : 1f, 0f);
                        float side = tangentLocal.x * (l.y - end.y) - tangentLocal.y * (l.x - end.x);
                        signedLeft = Mathf.Sign(side) * (l - end).magnitude;
                    }
                    break;
                }
                default:
                {
                    tangentLocal = Vector2.up;
                    float along = Mathf.Clamp(l.y, -h, h);
                    float dz = l.y - along;
                    signedLeft = Mathf.Sign(-l.x) * Mathf.Sqrt(l.x * l.x + dz * dz);
                    break;
                }
            }

            // Back to route space (inverse of the rotation above).
            var tangent = new Vector2(tangentLocal.x * cos + tangentLocal.y * sin, -tangentLocal.x * sin + tangentLocal.y * cos);
            return new TrackHit(signedLeft, tangent);
        }
    }
}
