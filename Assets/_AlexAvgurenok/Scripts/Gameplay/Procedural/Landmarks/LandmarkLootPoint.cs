using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Authored candidate loot spot inside a landmark prefab (pyramid floor, around the wreck, inside the wreck's hull).
    /// Placed by the kit builder where an item can never end up inside a wall; the landmark builder turns them into
    /// LegLandmarks spots. Inside spots also seed a track blockage wreck's hull loot (TrackBlockage).
    /// </summary>
    public sealed class LandmarkLootPoint : MonoBehaviour
    {
        [Tooltip("Under a roof (inside the wreck's hull): players have to climb in to reach it.")]
        [SerializeField] private bool _inside;

        public bool Inside => _inside;

#if UNITY_EDITOR
        public void EditorSetInside(bool inside) => _inside = inside;
#endif

        private void OnDrawGizmos()
        {
            Gizmos.color = _inside ? new Color(0.2f, 0.9f, 1f, 0.8f) : new Color(1f, 0.8f, 0.1f, 0.8f);
            Gizmos.DrawWireCube(transform.position + Vector3.up * 0.15f, new Vector3(0.4f, 0.3f, 0.4f));
        }
    }
}
