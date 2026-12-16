using System;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Pure pylon layout of one leg (route space, no Unity objects). Port of powerline_v1.py; reference values in
    /// Models/PowerLine/PowerLine_v1_testvectors.json.
    ///
    /// One pylon per rail tile, at the midpoint of the tile's centerline moved LateralOffset to the left of travel:
    /// straight (-d, 0); turns at the 45 deg point of the offset arc (inner radius R - d on a left turn, outer R + d
    /// on a right one). Stateless, so a leg never depends on its neighbours. Station tiles get no pylon: the line
    /// runs into the facade (StationAnchor). Each pylon faces the bisector of its two spans (angle towers).
    /// </summary>
    public static class PowerLineLayout
    {
        /// <summary>Tile-local (x, z) of the pylon of a tile of this kind.</summary>
        public static Vector2 SlotLocal(RailTileKind kind, float tileSize, float offset)
        {
            float h = tileSize * 0.5f, r = tileSize * 0.5f;
            float k = Mathf.Sqrt(0.5f);
            return kind switch
            {
                RailTileKind.TurnLeft => new Vector2(-h + (r - offset) * k, -h + (r - offset) * k),
                RailTileKind.TurnRight => new Vector2(h - (r + offset) * k, -h + (r + offset) * k),
                _ => new Vector2(-offset, 0f),
            };
        }

        /// <summary>Route-space pylon positions of a leg, one per placement, in travel order.</summary>
        public static void LegPylons(IReadOnlyList<RailRouteLayout.Placement> placements, Func<Vector2Int, Vector3> cellCenter,
                                     float tileSize, float offset, List<Vector3> result)
        {
            result.Clear();
            foreach (RailRouteLayout.Placement p in placements)
            {
                Vector2 local = SlotLocal(p.Kind, tileSize, offset);
                Quaternion yaw = Quaternion.Euler(0f, RailRouteLayout.YawDegrees(p.EntryHeading), 0f);
                result.Add(cellCenter(p.Cell) + yaw * new Vector3(local.x, 0f, local.y));
            }
        }

        /// <summary>
        /// Wire end frame origin at a station facade. Stations stand on a Forward row, so the frame yaw is 0;
        /// front = the facade the train leaves through (+Z), the wires end FacadeInset inside the block.
        /// </summary>
        public static Vector3 StationAnchor(Vector3 stationCellCenter, float depth, bool front, PowerLineSettings s)
        {
            float z = front ? depth * 0.5f - s.FacadeInset : -depth * 0.5f + s.FacadeInset;
            return stationCellCenter + new Vector3(-s.LateralOffset, 0f, z);
        }

        /// <summary>Yaw (deg) of every pylon: the bisector of the incoming and outgoing span directions.</summary>
        public static void Yaws(IReadOnlyList<Vector3> pylons, Vector3 start, Vector3 end, List<float> result)
        {
            result.Clear();
            for (int i = 0; i < pylons.Count; i++)
            {
                Vector3 prev = i == 0 ? start : pylons[i - 1];
                Vector3 next = i == pylons.Count - 1 ? end : pylons[i + 1];
                Vector3 d1 = Flat(pylons[i] - prev).normalized;
                Vector3 d2 = Flat(next - pylons[i]).normalized;
                Vector3 f = d1 + d2;
                result.Add(Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg);
            }
        }

        private static Vector3 Flat(Vector3 v) => new(v.x, 0f, v.z);
    }
}
