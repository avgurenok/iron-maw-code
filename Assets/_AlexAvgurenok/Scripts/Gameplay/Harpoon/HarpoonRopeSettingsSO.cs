using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Harpoon rope options shared by every launcher (Settings/Items/HarpoonRopeSettings.asset, wired by the builder).
    /// Walkable Rope is an experimental, risky feature: decide before a build whether it ships.
    /// </summary>
    [CreateAssetMenu(fileName = "HarpoonRopeSettings", menuName = "IRON MAW/Harpoon/Rope Settings")]
    public class HarpoonRopeSettingsSO : ScriptableObject
    {
        [Header("EXPERIMENTAL: walkable rope")]
        [Tooltip("A harpoon stuck in the world or the train turns its rope into a narrow plank players can walk on. " +
                 "Bodies on it are not carried by anything: a rope tied from a moving train to the ground stretches under them. " +
                 "Every machine builds the planks from the same synced harpoon state, so nothing extra goes over the network.")]
        [SerializeField] private bool _walkableRope;

        [Tooltip("Plank length along the rope, meters. Fewer, longer planks are cheaper; the rope curve gets coarser.")]
        [SerializeField, Min(0.25f)] private float _segmentLength = 1.5f;
        [Tooltip("Planks per rope at most; a longer rope gets longer planks.")]
        [SerializeField, Range(2, 128)] private int _maxSegments = 48;
        [Tooltip("Walking width, meters.")]
        [SerializeField, Min(0.05f)] private float _plankWidth = 0.35f;
        [SerializeField, Min(0.01f)] private float _plankThickness = 0.08f;
        [Tooltip("Planks are rebuilt only once a rope point moved farther than this in the launcher's space, meters.")]
        [SerializeField, Min(0.001f)] private float _rebuildThreshold = 0.03f;
        [SerializeField] private string _layerName = "Default";

        public bool WalkableRope => _walkableRope;
        public float SegmentLength => _segmentLength;
        public int MaxSegments => _maxSegments;
        public float PlankWidth => _plankWidth;
        public float PlankThickness => _plankThickness;
        public float RebuildThreshold => _rebuildThreshold;
        public string LayerName => _layerName;

#if UNITY_EDITOR
        /// <summary>Editor toggle (IRON MAW/Items/Toggle Walkable Harpoon Rope).</summary>
        public void EditorSetWalkable(bool walkable) => _walkableRope = walkable;
#endif
    }
}
