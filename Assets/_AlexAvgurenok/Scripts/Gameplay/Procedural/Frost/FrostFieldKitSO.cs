using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Frost fields of a leg: big ice discs in the forest (a map cell to walk around), a few ice spikes, sometimes good
    /// loot in the middle. Pieces are filled by IRON MAW/Railroad/Rebuild Frost Field Kit (FrostFieldKitBuilder);
    /// numbers are hand-tuned.
    /// </summary>
    [CreateAssetMenu(menuName = "IRON MAW/Frost Field Kit", fileName = "FrostFieldKit")]
    public sealed class FrostFieldKitSO : ScriptableObject
    {
        [Header("Placement")]
        [Tooltip("First leg with frost fields (leg 0 is the tutorial).")]
        [SerializeField, Min(0)] private int _firstLeg = 1;
        [Tooltip("Fields per leg (inclusive); fewer when the land is narrow.")]
        [SerializeField] private Vector2Int _perLeg = new(2, 4);
        [Tooltip("Ice radius, m.")]
        [SerializeField] private Vector2 _radius = new(38f, 60f);
        [Tooltip("Nearest ice edge to the track centerline, m: keeps the hook band and the train path clear.")]
        [SerializeField, Min(0f)] private float _minEdgeFromTrack = 34f;
        [Tooltip("Farthest field center from the track, m.")]
        [SerializeField, Min(0f)] private float _maxCenterFromTrack = 280f;
        [Tooltip("Minimal gap between two fields' edges, m.")]
        [SerializeField, Min(0f)] private float _gap = 60f;
        [Tooltip("Gap kept from landmark footprints, m.")]
        [SerializeField, Min(0f)] private float _landmarkGap = 20f;
        [Tooltip("Station facade lines stay this far from the ice, m.")]
        [SerializeField, Min(0f)] private float _stationMargin = 40f;

        [Header("Pieces")]
        [Tooltip("Zone prefab: SphereCollider trigger + FrostAnomalyZone + ambient particles. No NetworkObject, no renderers.")]
        [SerializeField] private GameObject _zonePrefab;
        [Tooltip("Unit ice disc (diameter 1 m), drawn instanced by the leg's scatter layer.")]
        [SerializeField] private GameObject _iceDisc;
        [SerializeField, Min(0.001f)] private float _discThickness = 0.06f;
        [Tooltip("Ice disc lifted off the ground, m: no z-fighting with the PSX-snapped snow.")]
        [SerializeField, Min(0f)] private float _discLift = 0.05f;
        [Tooltip("Spike field spikes with the ice material (plain mesh prefabs).")]
        [SerializeField] private LandmarkPiece[] _spikes = Array.Empty<LandmarkPiece>();
        [SerializeField] private Vector2Int _spikesPerField = new(10, 18);
        [Tooltip("Spike scale (the source spikes are 18-30 m tall).")]
        [SerializeField] private Vector2 _spikeScale = new(0.06f, 0.16f);
        [Tooltip("Chance that a spike is a big one (the source spikes are 18-30 m tall).")]
        [SerializeField, Range(0f, 1f)] private float _bigSpikeChance = 0.15f;
        [SerializeField] private Vector2 _bigSpikeScale = new(0.3f, 0.55f);
        [Tooltip("Spikes keep this far from the center (loot) and inside this share of the radius.")]
        [SerializeField] private Vector2 _spikeRing = new(5f, 0.9f);

        [Header("Loot in the middle")]
        [SerializeField, Range(0f, 1f)] private float _lootChance = 0.65f;
        [SerializeField] private Vector2Int _lootCount = new(1, 2);
        [SerializeField] private LandmarkLootEntry[] _loot = Array.Empty<LandmarkLootEntry>();

        public int FirstLeg => _firstLeg;
        public Vector2Int PerLeg => _perLeg;
        public Vector2 Radius => _radius;
        public float MinEdgeFromTrack => _minEdgeFromTrack;
        public float MaxCenterFromTrack => _maxCenterFromTrack;
        public float Gap => _gap;
        public float LandmarkGap => _landmarkGap;
        public float StationMargin => _stationMargin;
        public GameObject ZonePrefab => _zonePrefab;
        public GameObject IceDisc => _iceDisc;
        public float DiscThickness => _discThickness;
        public float DiscLift => _discLift;
        public LandmarkPiece[] Spikes => _spikes;
        public Vector2Int SpikesPerField => _spikesPerField;
        public Vector2 SpikeScale => _spikeScale;
        public float BigSpikeChance => _bigSpikeChance;
        public Vector2 BigSpikeScale => _bigSpikeScale;
        public Vector2 SpikeRing => _spikeRing;
        public float LootChance => _lootChance;
        public Vector2Int LootCount => _lootCount;
        public LandmarkLootEntry[] Loot => _loot;

#if UNITY_EDITOR
        public void EditorSetPieces(GameObject zone, GameObject disc, LandmarkPiece[] spikes, LandmarkLootEntry[] loot)
        {
            _zonePrefab = zone;
            _iceDisc = disc;
            _spikes = spikes;
            if (_loot == null || _loot.Length == 0) _loot = loot;
        }
#endif
    }
}
