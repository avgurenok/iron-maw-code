using System;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>One distance band of forest loot (distance from the track centerline, both sides).</summary>
    [Serializable]
    public struct FieldLootBand
    {
        public string Name;
        [Min(0f)] public float From;
        [Min(0f)] public float To;
        [Tooltip("Spots per hectare in a plain patch (before the strange/plain multipliers).")]
        [Min(0f)] public float PerHectare;
        public LandmarkLootEntry[] Table;
        [Tooltip("Items per spot, min..max (0 = 1): a small heap reads from a moving train and in the dark, a lone item " +
                 "in the grass does not.")]
        public Vector2Int Cluster;
        [Tooltip("Ignore the leg pacing density curve: loot grabbed without stopping (the hook band) stays even along " +
                 "the leg and becomes the reward of the final run.")]
        public bool FlatAlongLeg;
        [Tooltip("Route difficulty: density times RouteDifficultySO.RiskyLoot(leg). The risky supply (deep forest, map " +
                 "edge) grows with the leg number while the safe one near the track stays flat.")]
        public bool GrowsWithRoute;

        public int RollClusterSize(DeterministicRNG rng)
        {
            int min = Mathf.Max(1, Cluster.x), max = Mathf.Max(min, Cluster.y);
            return min == max ? min : rng.Range(min, max + 1);
        }
    }

    /// <summary>
    /// Loose loot of the leg forest, by distance band: hook band (grab on the move), warning band past the power line,
    /// deep forest and the map edge. Strange patches (oddities, anomalies) hold more of it. Rolled on every machine
    /// with the forest; LandmarkLootSpawner (server) spawns an item only when a player or the train comes near.
    /// </summary>
    [CreateAssetMenu(menuName = "IRON MAW/Field Loot", fileName = "FieldLoot")]
    public sealed class FieldLootSO : ScriptableObject
    {
        [Tooltip("First leg with field loot (leg 0 is the tutorial).")]
        [SerializeField, Min(0)] private int _firstLeg = 1;
        [SerializeField] private FieldLootBand[] _bands = Array.Empty<FieldLootBand>();
        [Tooltip("Density multiplier in patches with an oddity or anomaly.")]
        [SerializeField, Min(0f)] private float _strangeMultiplier = 2.5f;
        [Tooltip("Density multiplier in plain patches.")]
        [SerializeField, Min(0f)] private float _plainMultiplier = 0.7f;
        [Tooltip("Leg pacing: density multiplier by leg progress 0..1 (by track tile). Rich in the middle (the window to " +
                 "stop and search), sparse in the last stretch (the run to the station). Averages about 1.")]
        [SerializeField] private AnimationCurve _densityByLegProgress = new(
            new Keyframe(0f, 0.8f), new Keyframe(0.25f, 1.3f), new Keyframe(0.65f, 1.3f),
            new Keyframe(0.8f, 0.5f), new Keyframe(1f, 0.4f));
        [Tooltip("No field loot inside landmark footprints. Off = items may land inside landmark buildings and spikes (not collision-checked).")]
        [SerializeField] private bool _keepOutOfLandmarks = true;
        [Tooltip("Footprint radius of an item, m, against trees, rocks and other items.")]
        [SerializeField, Min(0.1f)] private float _itemRadius = 0.7f;
        [Tooltip("Nearest distance to the track centerline, m (train hull + margin).")]
        [SerializeField, Min(0f)] private float _trackClearance = 4.5f;
        [Tooltip("Half width kept free around the power line axis, m (pylons stand on it).")]
        [SerializeField, Min(0f)] private float _powerLineAxisClear = 5f;
        [Tooltip("Leg conditions: a bonus layer of this many times the normal density is rolled on its own stream with a " +
                 "rank per spot; the server spawns a bonus spot when the leg condition's bonus over this capacity reaches its rank. " +
                 "The largest FieldLootBonus + HookBandBonus of any condition must fit.")]
        [SerializeField, Min(0f)] private float _conditionBonusCapacity = 1.5f;

        public int FirstLeg => _firstLeg;
        public FieldLootBand[] Bands => _bands;
        public float StrangeMultiplier => _strangeMultiplier;
        public float PlainMultiplier => _plainMultiplier;
        /// <summary>Density multiplier at a leg progress 0..1 (1 when the curve is missing).</summary>
        public float DensityAt(float legProgress) =>
            _densityByLegProgress != null && _densityByLegProgress.length > 0
                ? Mathf.Max(0f, _densityByLegProgress.Evaluate(Mathf.Clamp01(legProgress)))
                : 1f;
        public bool KeepOutOfLandmarks => _keepOutOfLandmarks;
        public float ItemRadius => _itemRadius;
        public float TrackClearance => _trackClearance;
        public float PowerLineAxisClear => _powerLineAxisClear;
        public float ConditionBonusCapacity => _conditionBonusCapacity;

        /// <summary>Band index at a distance from the track, -1 = none.</summary>
        public int BandAt(float distance)
        {
            for (int i = 0; i < _bands.Length; i++)
                if (distance >= _bands[i].From && distance < _bands[i].To) return i;
            return -1;
        }

        public float MaxPerHectare
        {
            get
            {
                float max = 0f;
                foreach (FieldLootBand band in _bands) max = Mathf.Max(max, band.PerHectare);
                return max;
            }
        }
    }
}
