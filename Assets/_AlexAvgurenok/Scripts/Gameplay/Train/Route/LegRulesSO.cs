using System;
using UnityEngine;
using UnityEngine.Serialization;

namespace Avgurenok.Gameplay
{
    /// <summary>Heat loss multiplier while the player's warmth is at or below <see cref="BelowWarmth"/>.</summary>
    [Serializable]
    public struct HeatLossBand
    {
        [Range(0f, 100f)] public float BelowWarmth;
        [Min(0f)] public float Multiplier;
    }

    /// <summary>One authored pickup (or a small heap) beside the track of a leg.</summary>
    [Serializable]
    public class LegLootEntry
    {
        [Tooltip("Registered network prefab.")]
        public HeldItemBase Prefab;
        [Tooltip("Meters along the track from the departure station's exit gate.")]
        [Min(0f)] public float AlongMeters;
        [Tooltip("Meters sideways from the track center: + right (the lake), - left (the land).")]
        public float SideMeters = 6f;
        [Min(1)] public int Count = 1;
        [Tooltip("Heap radius when Count > 1, m.")]
        [Min(0f)] public float Spread = 0.8f;
        [Tooltip("Count is a minimum: the heap grows until it carries the train from a dead fire here to the next station " +
                 "(leg length depends on the seed's turns). For the heap where the train runs dry.")]
        public bool FinishLeg;
        [Tooltip("Lay it in a coal crate (kit Shop_CoalBox) the world generator puts here on every machine.")]
        public bool InCrate;
        [Tooltip("The forest keeps this radius clear of stumps, rocks, trees and fences, m (grass stays off the middle).")]
        [Min(0f)] public float ClearRadius = 5f;
        [Tooltip("A small beacon mast stands next to it, farther from the track (RailroadGenerator's loot beacon).")]
        public bool MarkWithBeacon;

        /// <summary>
        /// World point of the entry beside a STRAIGHT leg: from the exit gate along the station's forward. The spawner
        /// walks the real path instead; both agree on straight legs (the tutorial leg is always straight).
        /// </summary>
        public Vector3 StraightPoint(Vector3 exitDoor, Vector3 forward)
        {
            forward = Vector3.ProjectOnPlane(forward, Vector3.up).normalized;
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            return exitDoor + forward * AlongMeters + right * SideMeters;
        }
        [Tooltip("Why it lies there (designer note, not shown in game).")]
        public string Note;
    }

    /// <summary>Rules of one leg: which threats run, how the cold bites, what lies beside the track, the dead-end crate.</summary>
    [Serializable]
    public class LegProfile
    {
        [Tooltip("Leg index = the station it departs from (0 = tutorial leg S0 -> S1). Ignored on the default profile.")]
        [Min(0)] public int Leg;

        [Header("Threats")]
        public bool Persecutor = true;
        public bool Owl = true;
        public bool Hunter = true;
        public bool MeatDogs = true;

        [Header("Cold")]
        [Tooltip("Heat loss multipliers by the player's own warmth, lowest band that applies wins. Empty = x1. " +
                 "Station-docked time counts as this leg too.")]
        public HeatLossBand[] HeatLossBands = Array.Empty<HeatLossBand>();

        [Header("Loot")]
        [Tooltip("Authored pickups spawned beside this leg's track when the departure station docks (server).")]
        public LegLootEntry[] Loot = Array.Empty<LegLootEntry>();

        [Header("Dead-end crate")]
        [Tooltip("When the boiler and the fuel around can no longer reach the next station, a coal crate is dropped " +
                 "once per run where the train will stop (RescueCoalDrop).")]
        public bool RescueCrate;

        /// <summary>Loss multiplier for a player at <paramref name="warmth"/>.</summary>
        public float HeatLossMultiplier(float warmth)
        {
            float multiplier = 1f, best = float.PositiveInfinity;
            if (HeatLossBands == null) return multiplier;
            foreach (HeatLossBand band in HeatLossBands)
            {
                if (warmth > band.BelowWarmth || band.BelowWarmth >= best) continue;
                best = band.BelowWarmth;
                multiplier = band.Multiplier;
            }
            return multiplier;
        }
    }

    /// <summary>
    /// Per-leg rules (Settings/Route/LegRules.asset, referenced by StationDirector). Data only; each system asks
    /// <see cref="StationDirector.CurrentLegRules"/> for the leg it is on. A leg without an override uses the default.
    /// </summary>
    [CreateAssetMenu(fileName = "LegRules", menuName = "IRON MAW/Route/Leg Rules")]
    public class LegRulesSO : ScriptableObject
    {
        [SerializeField] private LegProfile _default = new();
        [SerializeField] private LegProfile[] _overrides = Array.Empty<LegProfile>();

        [Header("First departure")]
        [Tooltip("Gauge reading the session's first departure needs (ThrottleLever fuel gate). Matches the free coal at " +
                 "station 0 (StationShopSettings start coal): 2 CoalSmall = 32, so the tutorial leg runs dry on the way.")]
        [SerializeField, Range(0f, 100f)] private float _firstDeparturePressure = 30f;

        [Header("Pacing")]
        [Tooltip("Tension curve and phases of every leg (LegPacing, read by the Persecutor and other threats).")]
        [SerializeField] private LegPacingSettings _pacing = new();

        [Header("Route difficulty")]
        [Tooltip("Difficulty by leg NUMBER (Settings/Route/RouteDifficulty.asset). Required.")]
        [SerializeField] private RouteDifficultySO _difficulty;

        [Header("Track blockages")]
        [Tooltip("Mid-leg snow piles and wrecks (Settings/Route/TrackBlockages.asset). Empty = no blockages.")]
        [SerializeField] private TrackBlockageSO _blockages;

        [Header("Anomalous Remnants")]
        [Tooltip("Rare cursed Remnants (Settings/Items/AnomalousRemnants.asset). Empty = none.")]
        [SerializeField] private AnomalySettingsSO _anomalies;

        [Header("Leg conditions")]
        [Tooltip("Per-leg conditions and the Route Advisory board (Settings/LegConditions/LegConditions.asset). Empty = every leg Normal.")]
        [SerializeField] private LegConditionSettingsSO _conditions;

        [Header("Dead-end crate")]
        [Tooltip("Money charged once the crate is issued (the balance may go negative). Never touches the payout rate.")]
        [SerializeField, Min(0), FormerlySerializedAs("_rescueFineVouchers")] private int _rescueFineMoney = 100;
        [Tooltip("Red bottom-line notice for every player when the crate is dropped.")]
        [SerializeField] private string _rescueNotice = "EMERGENCY FUEL ALLOCATION ISSUED.\n$100 CHARGED.";

        public LegProfile Default => _default;
        public LegPacingSettings Pacing => _pacing ??= new LegPacingSettings();
        [NonSerialized] private RouteDifficultySO _defaultDifficulty;

        /// <summary>Never null: a missing asset is an error and falls back to RouteDifficultySO's code defaults.</summary>
        public RouteDifficultySO Difficulty
        {
            get
            {
                if (_difficulty != null) return _difficulty;
                if (_defaultDifficulty == null)
                {
                    Debug.LogError($"[{nameof(LegRulesSO)}] {name} has no RouteDifficultySO; using code defaults.", this);
                    _defaultDifficulty = CreateInstance<RouteDifficultySO>();
                    _defaultDifficulty.hideFlags = HideFlags.HideAndDontSave;
                }
                return _defaultDifficulty;
            }
        }
        /// <summary>Blockage settings; null = no blockages.</summary>
        public TrackBlockageSO Blockages => _blockages;
        /// <summary>Anomalous Remnant settings; null = none spawn.</summary>
        public AnomalySettingsSO Anomalies => _anomalies;
        /// <summary>Leg condition settings; null = every leg Normal.</summary>
        public LegConditionSettingsSO Conditions => _conditions;
        public float FirstDeparturePressure => _firstDeparturePressure;
        public int RescueFineMoney => _rescueFineMoney;
        public string RescueNotice => _rescueNotice;

        public LegProfile For(int leg)
        {
            if (_overrides != null)
                foreach (LegProfile profile in _overrides)
                    if (profile != null && profile.Leg == leg) return profile;
            return _default ?? new LegProfile();
        }

#if UNITY_EDITOR
        public void EditorSetBlockages(TrackBlockageSO blockages) => _blockages = blockages;
        public void EditorSetAnomalies(AnomalySettingsSO anomalies) => _anomalies = anomalies;
        public void EditorSetConditions(LegConditionSettingsSO conditions) => _conditions = conditions;

        public void EditorSetup(LegProfile fallback, LegProfile[] overrides)
        {
            _default = fallback;
            _overrides = overrides;
        }
#endif
    }
}
