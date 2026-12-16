using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Tile templates for the railroad generator. Built and rebaked by IRON MAW/Railroad/Bake Rail Tiles;
    /// only replacement prefabs are meant to be edited by hand.
    /// </summary>
    [CreateAssetMenu(fileName = "RailTileSet", menuName = "Scriptable Objects/Procedural/Rail Tile Set")]
    public class RailTileSetSO : ScriptableObject
    {
        [Tooltip("Square tile side, m. Turn radius is half the side.")]
        [SerializeField, Min(20f)] private float _tileSize = 200f;
        [Tooltip("Rail top height above the spline axis, m (measured from the mesh during baking).")]
        [SerializeField] private float _railTopHeight = 0.2f;

        [SerializeField, RequiredValue] private RailTile _straight;
        [SerializeField, RequiredValue] private RailTile _turnLeft;
        [SerializeField, RequiredValue] private RailTile _turnRight;
        [Tooltip("Empty ground tile around the route so there is no world edge underfoot.")]
        [SerializeField, RequiredValue] private GameObject _ground;

        public float TileSize => _tileSize;
        public float TurnRadius => _tileSize * 0.5f;
        public float RailTopHeight => _railTopHeight;
        public GameObject Ground => _ground;

        public RailTile Get(RailTileKind kind) => kind switch
        {
            RailTileKind.TurnLeft => _turnLeft,
            RailTileKind.TurnRight => _turnRight,
            _ => _straight,
        };

        public float LengthOf(RailTileKind kind)
            => kind == RailTileKind.Straight ? _tileSize : Mathf.PI * 0.5f * TurnRadius;

#if UNITY_EDITOR
        public void EditorSetup(float tileSize, float railTopHeight, RailTile straight, RailTile left, RailTile right, GameObject ground)
        {
            _tileSize = tileSize;
            _railTopHeight = railTopHeight;
            _straight = straight;
            _turnLeft = left;
            _turnRight = right;
            _ground = ground;
        }
#endif
    }
}
