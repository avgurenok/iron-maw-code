using UnityEngine;
using WSMGameStudio.Splines;

namespace Avgurenok.Gameplay
{
    public enum RailTileKind : byte { Straight, TurnLeft, TurnRight }

    /// <summary>
    /// One railroad tile template (TileSize x TileSize square). Centered at origin; the train enters at the
    /// middle of the -Z edge heading +Z and exits at +Z (straight), -X (left) or +X (right), so tiles snap on the grid.
    /// Centerline is the WSM spline the rail mesh was baked from (RailTileBaker) and that TrainPath follows,
    /// so visuals and the train path always match.
    /// </summary>
    public class RailTile : MonoBehaviour
    {
        [SerializeField] private RailTileKind _kind;
        [SerializeField, RequiredValue] private Spline _centerline;

        public RailTileKind Kind => _kind;
        public Spline Centerline => _centerline;

#if UNITY_EDITOR
        public void EditorSetup(RailTileKind kind, Spline centerline)
        {
            _kind = kind;
            _centerline = centerline;
        }
#endif
    }
}
