using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Hidden station stash: how many cheap items each station hides on its platform, what they are (weighted, the better
    /// the rarer) and how the hiding spots are chosen. Read by StationHiddenLoot (server). Setup: IRON MAW/Route/Setup Leg Rules.
    /// </summary>
    [CreateAssetMenu(menuName = "IRON MAW/Station Hidden Loot", fileName = "StationHiddenLoot")]
    public sealed class StationHiddenLootSO : ScriptableObject
    {
        [Tooltip("Items per station, inclusive bounds.")]
        [SerializeField] private Vector2Int _count = new(1, 4);
        [SerializeField] private LandmarkLootEntry[] _table = Array.Empty<LandmarkLootEntry>();

        [Header("Spots")]
        [Tooltip("Candidate grid step on the platform, m.")]
        [SerializeField, Min(0.25f)] private float _gridStep = 1f;
        [Tooltip("Keep this far from the platform side wall, m (items never touch it).")]
        [SerializeField, Min(0f)] private float _wallMargin = 1f;
        [Tooltip("Keep this far from the platform coping, m.")]
        [SerializeField, Min(0f)] private float _edgeMargin = 1.2f;
        [Tooltip("Nothing static within this radius of an item (no spawning inside another mesh).")]
        [SerializeField, Min(0.1f)] private float _clearRadius = 0.8f;
        [Tooltip("No item along the docked train (tail to nose) or within this gap past its ends, at any platform depth, m.")]
        [SerializeField, Min(0f)] private float _trainGap = 6f;
        [Tooltip("Farther from the train scores higher: full bonus this far (along the track) past the train gap, m.")]
        [SerializeField, Min(1f)] private float _farReach = 20f;
        [Tooltip("A spot must be anchored: within the wall-hug band, or at least this share of cover rays hit a prop. " +
                 "Open floor (mid-platform, nothing around) is never used unless the station has no anchored spot at all.")]
        [SerializeField, Range(0f, 1f)] private float _minCover = 0.3f;
        [Tooltip("Items keep at least this far apart; relaxed to the fallback when the platform is short of spots.")]
        [SerializeField, Min(0f)] private float _spacing = 10f;
        [SerializeField, Min(0f)] private float _spacingFallback = 5f;
        [Tooltip("Cover rays around a spot (at item height) and their length, m: hits on station props make it a hiding place.")]
        [SerializeField, Min(4)] private int _coverRays = 12;
        [SerializeField, Min(0.5f)] private float _coverReach = 2.5f;
        [Tooltip("No items within this distance (along the track) of the shop and altar bays, m.")]
        [SerializeField, Min(0f)] private float _propZoneMargin = 6f;
        [Tooltip("Lookout points along two lanes (platform coping and mid-platform), step m, and how far along the track each one counts, m.")]
        [SerializeField, Min(1f)] private float _eyeStep = 6f;
        [SerializeField, Min(1f)] private float _eyeReach = 30f;
        [Tooltip("Wall hugging: full bonus at the wall margin, fading out over this distance, m; corners (hall ends) add half again.")]
        [SerializeField, Min(0.5f)] private float _wallHugReach = 3f;
        [Tooltip("Score weights: cover (0..1), hidden from the platform coping (0..1), wall hug (0..1.5), random noise (0..1).")]
        [SerializeField, Min(0f)] private float _coverWeight = 1.5f;
        [SerializeField, Min(0f)] private float _hiddenWeight = 3f;
        [SerializeField, Min(0f)] private float _wallHugWeight = 1.5f;
        [Tooltip("Score weight of the distance from the train (0..1, see Far Reach).")]
        [SerializeField, Min(0f)] private float _farWeight = 1f;
        [SerializeField, Min(0f)] private float _noiseWeight = 0.5f;
        [Tooltip("Spawn height above the ground hit, m (the item settles onto it).")]
        [SerializeField, Min(0f)] private float _dropHeight = 0.3f;

        public Vector2Int Count => _count;
        public LandmarkLootEntry[] Table => _table;
        public float GridStep => _gridStep;
        public float WallMargin => _wallMargin;
        public float EdgeMargin => _edgeMargin;
        public float ClearRadius => _clearRadius;
        public float TrainGap => _trainGap;
        public float FarReach => _farReach;
        public float MinCover => _minCover;
        public float FarWeight => _farWeight;
        public float Spacing => _spacing;
        public float SpacingFallback => _spacingFallback;
        public int CoverRays => _coverRays;
        public float CoverReach => _coverReach;
        public float CoverWeight => _coverWeight;
        public float HiddenWeight => _hiddenWeight;
        public float PropZoneMargin => _propZoneMargin;
        public float EyeStep => _eyeStep;
        public float EyeReach => _eyeReach;
        public float WallHugReach => _wallHugReach;
        public float WallHugWeight => _wallHugWeight;
        public float NoiseWeight => _noiseWeight;
        public float DropHeight => _dropHeight;

        /// <summary>Weighted pick; null when the table is empty.</summary>
        public HeldItemBase Pick(DeterministicRNG rng)
        {
            float total = 0f;
            foreach (LandmarkLootEntry e in _table) if (e.Prefab != null) total += e.Weight;
            if (total <= 0f) return null;
            float roll = rng.Range(0f, total);
            foreach (LandmarkLootEntry e in _table)
            {
                if (e.Prefab == null) continue;
                roll -= e.Weight;
                if (roll <= 0f) return e.Prefab;
            }
            return null;
        }

#if UNITY_EDITOR
        public void EditorSetTable(LandmarkLootEntry[] table) => _table = table;
#endif
    }
}
