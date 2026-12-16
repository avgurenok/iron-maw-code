using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Points of interest of a leg (append only: serialized).</summary>
    public enum LandmarkKind : byte
    {
        SpikeField = 0,
        SpikePyramid = 1,
        CarrierWreck = 2,
        MeatCross = 3,
        WaitingQueue = 4,
    }

    /// <summary>How a landmark is pointed out to the train (append only: serialized).</summary>
    public enum LandmarkMarker : byte
    {
        Beacon = 0,
        TrashTrail = 1,
        KitTrail = 2,
    }

    /// <summary>A plain mesh prefab with its footprint radius (filled by the kit builder).</summary>
    [Serializable]
    public struct LandmarkPiece
    {
        public GameObject Prefab;
        [Min(0f)] public float Radius;
        [Min(0f)] public float Height;
    }

    [Serializable]
    public struct LandmarkEntry
    {
        public LandmarkKind Kind;
        [Min(0f)] public float Weight;
        [Tooltip("Footprint radius, m: the glade, the spacing from the track and from other landmarks.")]
        [Min(4f)] public float Radius;
    }

    [Serializable]
    public struct LandmarkLootEntry
    {
        public HeldItemBase Prefab;
        [Min(0f)] public float Weight;
    }

    /// <summary>
    /// Kit of leg points of interest: what may appear, how it is marked, its pieces and its loot.
    /// Built by IRON MAW/Railroad/Rebuild Landmark Kit (LandmarkKitBuilder); weights and numbers are hand-tuned.
    /// </summary>
    [CreateAssetMenu(menuName = "IRON MAW/Landmark Kit", fileName = "LandmarkKit")]
    public sealed class LandmarkKitSO : ScriptableObject
    {
        [Header("Placement")]
        [Tooltip("First leg that gets landmarks (leg 0 is the tutorial).")]
        [SerializeField, Min(0)] private int _firstLeg = 1;
        [Tooltip("Landmarks per leg (inclusive range); fewer when the leg is short or the land is narrow.")]
        [SerializeField] private Vector2Int _perLeg = new(1, 2);
        [Tooltip("Gap between the landmark edge and the track, m (the power line cut sits at ~45 +- 11).")]
        [SerializeField] private Vector2 _edgeFromTrack = new(60f, 70f);
        [Tooltip("Minimal distance between two landmark centers, m.")]
        [SerializeField, Min(0f)] private float _spacing = 300f;
        [Tooltip("Directed placement: this share of a leg's landmarks (rounded up) must stand in this leg-progress window " +
                 "(the explore window) before any other is accepted. Random inside, never absolute.")]
        [SerializeField] private Vector2 _directedWindow = new(0.2f, 0.65f);
        [SerializeField, Range(0f, 1f)] private float _directedShare = 0.5f;
        [Tooltip("At most LateStretchMax landmarks past this leg progress (the run to the station).")]
        [SerializeField, Range(0f, 1f)] private float _lateStretchFrom = 0.8f;
        [SerializeField, Min(0)] private int _lateStretchMax = 1;
        [Tooltip("Leg pacing: chance 0..1 to keep a candidate by the leg progress of its track point. Landmarks crowd the " +
                 "middle of the leg (the window to stop) and thin out on the run to the station.")]
        [SerializeField] private AnimationCurve _keepByLegProgress = new(
            new Keyframe(0f, 0.6f), new Keyframe(0.2f, 1f), new Keyframe(0.65f, 1f),
            new Keyframe(0.85f, 0.35f), new Keyframe(1f, 0.25f));
        [Tooltip("Station facade lines stay this far from a landmark edge, m.")]
        [SerializeField, Min(0f)] private float _stationMargin = 60f;
        [Tooltip("Ring past the footprint without big trees, m: the clearing reads from the train.")]
        [SerializeField, Min(0f)] private float _gladeMargin = 12f;
        [SerializeField] private LandmarkEntry[] _landmarks = Array.Empty<LandmarkEntry>();

        [Header("Marker choice (relative weights, picked once per landmark; 0 disables)")]
        [Tooltip("Weight of a tall beacon mast over the landmark.")]
        [SerializeField, Min(0f)] private float _beaconWeight = 1f;
        [Tooltip("Weight of a trail of junk (paper, small branches) leading from the track to the landmark.")]
        [SerializeField, Min(0f)] private float _trashTrailWeight = 2f;
        [Tooltip("Weight of a trail of station decor (Kit Trail list) leading from the track to the landmark.")]
        [SerializeField, Min(0f)] private float _kitTrailWeight = 1f;

        [Header("Markers")]
        [Tooltip("Station BeaconMast (PoiBeacon on top), scaled up to stand over the forest.")]
        [SerializeField] private GameObject _beaconPrefab;
        [SerializeField, Min(0.5f)] private float _beaconScale = 3.125f;
        [Tooltip("Junk laid along the trash trail (paper, small branches): never valuable.")]
        [SerializeField] private HeldItemBase[] _trashTrail = Array.Empty<HeldItemBase>();
        [SerializeField, Min(1f)] private float _trashSpacing = 5f;
        [Tooltip("One of these big Remnants stands upright among the first items of every trash trail.")]
        [SerializeField] private HeldItemBase[] _trailBait = Array.Empty<HeldItemBase>();
        [Tooltip("Distance from the track centerline of the first trash item, m (closer than the trail start).")]
        [SerializeField, Min(0f)] private float _trashFirstItem = 5f;
        [Tooltip("Stick with signal paper glued on: one always at the trail start, others replace some trail sheets.")]
        [SerializeField] private GameObject _trailStake;
        [SerializeField, Range(0f, 1f)] private float _stakeShare = 0.35f;
        [Tooltip("Lit flashlight dropped by the track, beam along the trail.")]
        [SerializeField] private HeldItemBase _trailFlashlight;
        [SerializeField, Range(0f, 1f)] private float _flashlightChance = 0.3f;
        [Tooltip("Station kit decor stood along the kit trail.")]
        [SerializeField] private LandmarkPiece[] _kitTrail = Array.Empty<LandmarkPiece>();
        [SerializeField, Min(2f)] private float _kitSpacing = 9f;
        [Tooltip("A trail starts this far from the track centerline, m (out of the train's way).")]
        [SerializeField, Min(0f)] private float _trailStart = 8f;

        [Header("Pieces")]
        [SerializeField] private LandmarkPiece[] _spikes = Array.Empty<LandmarkPiece>();
        [SerializeField] private LandmarkPiece[] _shards = Array.Empty<LandmarkPiece>();
        [SerializeField] private GameObject _pyramid;
        [SerializeField, Min(0f)] private float _pyramidRadius = 11f;
        [SerializeField] private GameObject _wreck;
        [SerializeField, Min(0f)] private float _wreckRadius = 12f;
        [SerializeField] private HeldItemBase _meat;
        [SerializeField] private LandmarkPiece _queueBarrier;
        [SerializeField] private LandmarkPiece _bench;
        [SerializeField] private LandmarkPiece[] _queueFront = Array.Empty<LandmarkPiece>();
        [SerializeField] private LandmarkPiece _lampPost;
        [Tooltip("Shadowless point light with a FogLightResponse; at most two per queue.")]
        [SerializeField] private GameObject _queueLight;

        [Header("Loot")]
        [SerializeField] private LandmarkLootEntry[] _remnants = Array.Empty<LandmarkLootEntry>();
        [SerializeField] private LandmarkLootEntry[] _coal = Array.Empty<LandmarkLootEntry>();
        [Tooltip("Loot points filled per landmark (inclusive range), out of the many candidate points it has.")]
        [SerializeField] private Vector2Int _lootPerLandmark = new(4, 7);
        [Tooltip("Share of the filled points that get coal instead of a Remnant.")]
        [SerializeField, Range(0f, 1f)] private float _coalShare = 0.3f;

        public int FirstLeg => _firstLeg;
        public Vector2Int PerLeg => _perLeg;
        public Vector2 EdgeFromTrack => _edgeFromTrack;
        public float Spacing => _spacing;
        public Vector2 DirectedWindow => _directedWindow;
        public float DirectedShare => _directedShare;
        public float LateStretchFrom => _lateStretchFrom;
        public int LateStretchMax => _lateStretchMax;
        /// <summary>Keep chance of a candidate at a leg progress 0..1 (1 when the curve is missing).</summary>
        public float KeepAt(float legProgress) =>
            _keepByLegProgress != null && _keepByLegProgress.length > 0
                ? Mathf.Clamp01(_keepByLegProgress.Evaluate(Mathf.Clamp01(legProgress)))
                : 1f;
        public float StationMargin => _stationMargin;
        public float GladeMargin => _gladeMargin;
        public LandmarkEntry[] Landmarks => _landmarks;
        public float BeaconWeight => _beaconWeight;
        public float TrashTrailWeight => _trashTrailWeight;
        public float KitTrailWeight => _kitTrailWeight;
        public GameObject BeaconPrefab => _beaconPrefab;
        public float BeaconScale => _beaconScale;
        public HeldItemBase[] TrashTrail => _trashTrail;
        public float TrashSpacing => _trashSpacing;
        public HeldItemBase[] TrailBait => _trailBait;
        public float TrashFirstItem => _trashFirstItem;
        public GameObject TrailStake => _trailStake;
        public float StakeShare => _stakeShare;
        public HeldItemBase TrailFlashlight => _trailFlashlight;
        public float FlashlightChance => _flashlightChance;
        public LandmarkPiece[] KitTrail => _kitTrail;
        public float KitSpacing => _kitSpacing;
        public float TrailStart => _trailStart;
        public LandmarkPiece[] Spikes => _spikes;
        public LandmarkPiece[] Shards => _shards;
        public GameObject Pyramid => _pyramid;
        public float PyramidRadius => _pyramidRadius;
        public GameObject Wreck => _wreck;
        public float WreckRadius => _wreckRadius;
        public HeldItemBase Meat => _meat;
        public LandmarkPiece QueueBarrier => _queueBarrier;
        public LandmarkPiece Bench => _bench;
        public LandmarkPiece[] QueueFront => _queueFront;
        public LandmarkPiece LampPost => _lampPost;
        public GameObject QueueLight => _queueLight;
        public LandmarkLootEntry[] Remnants => _remnants;
        public LandmarkLootEntry[] Coal => _coal;
        public Vector2Int LootPerLandmark => _lootPerLandmark;
        public float CoalShare => _coalShare;

#if UNITY_EDITOR
        public void EditorSetPieces(LandmarkPiece[] spikes, LandmarkPiece[] shards, GameObject pyramid, GameObject wreck,
            HeldItemBase meat, LandmarkPiece queueBarrier, LandmarkPiece bench, LandmarkPiece[] queueFront, LandmarkPiece lampPost,
            GameObject queueLight, GameObject beacon, HeldItemBase[] trash, LandmarkPiece[] kitTrail,
            LandmarkLootEntry[] remnants, LandmarkLootEntry[] coal, HeldItemBase[] trailBait)
        {
            _trailBait = trailBait;
            _spikes = spikes; _shards = shards; _pyramid = pyramid; _wreck = wreck; _meat = meat;
            _queueBarrier = queueBarrier; _bench = bench; _queueFront = queueFront; _lampPost = lampPost; _queueLight = queueLight;
            _beaconPrefab = beacon; _trashTrail = trash; _kitTrail = kitTrail; _remnants = remnants; _coal = coal;
            if (_landmarks == null || _landmarks.Length == 0)
                _landmarks = new[]
                {
                    new LandmarkEntry { Kind = LandmarkKind.SpikeField, Weight = 1.2f, Radius = 40f },
                    new LandmarkEntry { Kind = LandmarkKind.SpikePyramid, Weight = 1f, Radius = 34f },
                    new LandmarkEntry { Kind = LandmarkKind.CarrierWreck, Weight = 1f, Radius = 22f },
                    new LandmarkEntry { Kind = LandmarkKind.MeatCross, Weight = 0.8f, Radius = 16f },
                    new LandmarkEntry { Kind = LandmarkKind.WaitingQueue, Weight = 1f, Radius = 22f },
                };
        }
#endif
    }
}
