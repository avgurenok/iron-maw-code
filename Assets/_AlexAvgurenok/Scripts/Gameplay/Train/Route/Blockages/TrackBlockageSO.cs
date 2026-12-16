using System;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>What lies across the rails. Serialized: append only.</summary>
    public enum TrackBlockageKind : byte
    {
        SnowPile = 0,
        Wreck = 1,
    }

    /// <summary>
    /// Mid-leg track blockages (Settings/Route/TrackBlockages.asset, referenced by LegRulesSO): how often a leg gets one, where,
    /// which kind, how long clearing it takes and what it gives. Read by RailroadGenerator (placement, deterministic per
    /// seed and leg) and StationDirector / TrackBlockage (runtime). Built by IRON MAW/Route/Rebuild Track Blockages.
    /// </summary>
    [CreateAssetMenu(fileName = "TrackBlockages", menuName = "IRON MAW/Route/Track Blockages")]
    public class TrackBlockageSO : ScriptableObject
    {
        [Header("How often (per leg)")]
        [Tooltip("First leg that may be blocked (leg 0 is the tutorial; leg 1 is the first real one).")]
        [SerializeField, Min(1)] private int _firstLeg = 2;
        [Tooltip("Chance a leg gets at least one blockage, by leg number.")]
        [SerializeField] private LinearLever _chance = new(0.7f, 0.025f, 0.85f, 2);
        [Tooltip("Chance a blocked leg gets a second one, by leg number (0 before FromLeg).")]
        [SerializeField] private LinearLever _secondChance = new(0.15f, 0.04f, 0.35f, 5);

        [Header("Where")]
        [Tooltip("Leg progress window (0 = exit gate, 1 = arrival). Never in the first stretch, never on the station's doorstep.")]
        [SerializeField] private Vector2 _progressWindow = new(0.45f, 0.9f);
        [Tooltip("Two blockages on one leg stand at least this share of the leg apart.")]
        [SerializeField, Range(0f, 0.4f)] private float _minProgressGap = 0.15f;
        [Tooltip("Straight tiles only; the blockage center keeps this far from either tile end, m (no turn under it).")]
        [SerializeField, Min(0f)] private float _tileEndMargin = 30f;
        [Tooltip("Lake check: the right side must be ice and the left land at this distance from the track, m.")]
        [SerializeField, Min(5f)] private float _sideProbe = 40f;
        [Tooltip("Forest, landmark trails, frost fields and field loot keep this radius around a blockage clear, m.")]
        [SerializeField, Min(0f)] private float _clearRadius = 22f;

        [Header("Which")]
        [Tooltip("Share of snow piles; the rest are wrecked Carriers.")]
        [SerializeField, Range(0f, 1f)] private float _snowPileShare = 0.65f;

        [Header("Clearing")]
        [Tooltip("Solo clearing time of a snow pile as a share of the leg's stop budget (RouteDifficultySO), clamped below.")]
        [SerializeField, Range(0f, 0.3f)] private float _digShareOfStopBudget = 0.06f;
        [Tooltip("Solo clearing time, s (min, max). Max is a hard cap for every blockage kind, wreck included.")]
        [SerializeField] private Vector2 _soloDigSeconds = new(10f, 18f);
        [Tooltip("The wreck digs this much slower than a pile (0.85 = 15 % slower).")]
        [SerializeField, Range(0.1f, 1f)] private float _wreckRate = 0.85f;
        [Tooltip("Each extra digger adds this rate (first digger 1.0): 2 diggers 1.7, 3 diggers 2.4.")]
        [SerializeField, Range(0f, 1f)] private float _extraDiggerRate = 0.7f;
        [Tooltip("Server: a digger counts while within this distance of the blockage surface, m.")]
        [SerializeField, Min(1f)] private float _digReach = 4.5f;
        [Tooltip("Server: a digger whose keepalive is older than this is dropped, s (client tab stalled).")]
        [SerializeField, Min(0.5f)] private float _digTimeout = 1.6f;

        [Header("Train")]
        [Tooltip("Gap between the stopped train's nose and the blockage, m.")]
        [SerializeField, Min(0.5f)] private float _stopClearance = 3f;
        [Tooltip("Autopilot braking, m/s^2 (stations use 4).")]
        [SerializeField, Min(0.5f)] private float _brakeDecel = 3f;
        [Tooltip("The stop takes over this far before the braking distance, m.")]
        [SerializeField, Min(0f)] private float _engageMargin = 30f;

        [Header("Shake")]
        [Tooltip("Visual tremble while someone digs: position amplitude of a snow pile, m.")]
        [SerializeField, Min(0f)] private float _shakePosition = 0.025f;
        [Tooltip("Visual tremble while someone digs: rotation amplitude of a snow pile, degrees.")]
        [SerializeField, Min(0f)] private float _shakeRotation = 0.8f;
        [Tooltip("Wreck amplitude as a share of the pile's: x = position, y = rotation (it is big).")]
        [SerializeField] private Vector2 _shakeWreckScale = new(0.3f, 0.6f);
        [Tooltip("Noise frequency, Hz.")]
        [SerializeField, Min(0.1f)] private float _shakeFrequency = 15f;
        [Tooltip("Amplitude multiplier during the collapse / fall (death animation).")]
        [SerializeField, Min(1f)] private float _shakeDeathMultiplier = 2.8f;
        [Tooltip("Ease in/out of the shake when digging starts/stops, s.")]
        [SerializeField, Min(0.01f)] private float _shakeEaseSeconds = 0.15f;
        [Tooltip("Extra amplitude per additional digger (0.15 = +15%).")]
        [SerializeField, Min(0f)] private float _shakePerExtraDigger = 0.15f;

        [Header("Loot (on clearing)")]
        [Tooltip("Items spawned beside the track when cleared, inclusive.")]
        [SerializeField] private Vector2Int _lootCount = new(2, 4);
        [Tooltip("Share of coal among them.")]
        [SerializeField, Range(0f, 1f)] private float _coalShare = 0.4f;
        [Tooltip("Items lie on the land side this far from the track center, m (never on the rails).")]
        [SerializeField] private Vector2 _lootLateral = new(4f, 8f);
        [Tooltip("Chance a wreck carries items inside its hull from the start, and how many (inclusive).")]
        [SerializeField, Range(0f, 1f)] private float _wreckInsideChance = 0.5f;
        [SerializeField] private Vector2Int _wreckInsideCount = new(1, 2);
        [SerializeField] private LandmarkLootEntry[] _remnants = Array.Empty<LandmarkLootEntry>();
        [SerializeField] private LandmarkLootEntry[] _coal = Array.Empty<LandmarkLootEntry>();

        [Header("Prefabs (registered network prefabs)")]
        [SerializeField] private TrackBlockage _snowPilePrefab;
        [SerializeField] private TrackBlockage _wreckPrefab;

        [Header("Notices (English keys, translated on each client)")]
        [SerializeField] private string _pileNotice = "TRACK OBSTRUCTED: SNOW.\nCLEAR IT BY HAND. HOLD E.";
        [SerializeField] private string _wreckNotice = "TRACK OBSTRUCTED: ABANDONED CARRIER.\nCLEAR IT BY HAND. HOLD E.";
        [SerializeField] private string _clearedNotice = "TRACK CLEAR. LEVER RELEASED.";
        [SerializeField] private Color _noticeInk = new(0.78f, 0.6f, 0.26f, 1f);
        [SerializeField] private Color _clearedInk = new(0.55f, 0.66f, 0.45f, 1f);
        [SerializeField, Min(1f)] private float _noticeSeconds = 7f;
        [Tooltip("Local player sees a notice only within this train distance (PlayerTrainProximity, about the Safe zone), m. " +
                 "Each notice (snow pile, wrecked Carrier, cleared) shows once per game.")]
        [SerializeField, Min(0f)] private float _noticeRange = 50f;

        public int FirstLeg => _firstLeg;
        public Vector2 ProgressWindow => _progressWindow;
        public float MinProgressGap => _minProgressGap;
        public float TileEndMargin => _tileEndMargin;
        public float SideProbe => _sideProbe;
        public float ClearRadius => _clearRadius;
        public float ExtraDiggerRate => _extraDiggerRate;
        public float DigReach => _digReach;
        public float DigTimeout => _digTimeout;
        public float StopClearance => _stopClearance;
        public float BrakeDecel => _brakeDecel;
        public float EngageMargin => _engageMargin;
        public float ShakePosition => _shakePosition;
        public float ShakeRotation => _shakeRotation;
        public Vector2 ShakeWreckScale => _shakeWreckScale;
        public float ShakeFrequency => _shakeFrequency;
        public float ShakeDeathMultiplier => _shakeDeathMultiplier;
        public float ShakeEaseSeconds => _shakeEaseSeconds;
        public float ShakePerExtraDigger => _shakePerExtraDigger;
        public Vector2Int LootCount => _lootCount;
        public float CoalShare => _coalShare;
        public Vector2 LootLateral => _lootLateral;
        public float WreckInsideChance => _wreckInsideChance;
        public Vector2Int WreckInsideCount => _wreckInsideCount;
        public LandmarkLootEntry[] Remnants => _remnants;
        public LandmarkLootEntry[] Coal => _coal;
        public string NoticeFor(TrackBlockageKind kind) => kind == TrackBlockageKind.Wreck ? _wreckNotice : _pileNotice;
        public string ClearedNotice => _clearedNotice;
        public Color NoticeInk => _noticeInk;
        public Color ClearedInk => _clearedInk;
        public float NoticeSeconds => _noticeSeconds;
        public float NoticeRange => _noticeRange;

        public TrackBlockage PrefabFor(TrackBlockageKind kind) => kind == TrackBlockageKind.Wreck ? _wreckPrefab : _snowPilePrefab;

        public float ChanceAt(int leg) => leg < _firstLeg ? 0f : Mathf.Clamp01(_chance.At(leg));
        public float SecondChanceAt(int leg) => leg < _firstLeg || leg < _secondChance.FromLeg ? 0f : Mathf.Clamp01(_secondChance.At(leg));
        public float SnowPileShare => _snowPileShare;

        /// <summary>Clearing rate of <paramref name="diggers"/> together, in solo units: 1, 1.7, 2.4, ...</summary>
        public float CrewRate(int diggers) => diggers <= 0 ? 0f : 1f + _extraDiggerRate * (diggers - 1);

        /// <summary>Solo seconds to clear a blockage of <paramref name="kind"/> on <paramref name="leg"/>.</summary>
        public float SoloSeconds(TrackBlockageKind kind, int leg, RouteDifficultySO difficulty)
        {
            float budget = difficulty != null ? difficulty.StopBudgetSeconds(leg) : 300f;
            float pile = Mathf.Clamp(budget * _digShareOfStopBudget, _soloDigSeconds.x, Mathf.Max(_soloDigSeconds.x, _soloDigSeconds.y));
            float max = Mathf.Max(_soloDigSeconds.x, _soloDigSeconds.y);
            // The max is a hard cap for every kind: the wreck's slowdown never pushes it past it.
            return kind == TrackBlockageKind.Wreck ? Mathf.Min(pile / Mathf.Max(0.05f, _wreckRate), max) : pile;
        }

#if UNITY_EDITOR
        public void EditorSetup(TrackBlockage pile, TrackBlockage wreck, LandmarkLootEntry[] remnants, LandmarkLootEntry[] coal)
        {
            _snowPilePrefab = pile;
            _wreckPrefab = wreck;
            _remnants = remnants;
            _coal = coal;
        }
#endif
    }
}
