using System;
using Avgurenok.API;
using UnityEngine;
using UnityEngine.Audio;

namespace Avgurenok.Gameplay
{
    /// <summary>The curse of an anomalous Remnant. Serialized and networked as a byte: append only.</summary>
    public enum AnomalyType : byte
    {
        None = 0,
        /// <summary>Acid green, while carried: the Hunter and the Owl come for the carrier.</summary>
        Lure = 1,
        /// <summary>Toxic yellow, aboard: the boiler drains faster.</summary>
        Drain = 2,
        /// <summary>Magenta, aboard: the Persecutor chasing the Carrier gets faster.</summary>
        Beacon = 3,
        /// <summary>Ice cyan, while carried: the carrier loses warmth fast; the heaviest.</summary>
        Cold = 4,
        /// <summary>Violet, while carried: cannot be dropped for a while off the train.</summary>
        Sticky = 5,
    }

    /// <summary>
    /// Anomalous (cursed) Remnants (Settings/Items/AnomalousRemnants.asset, referenced by LegRulesSO): how many a leg gets,
    /// where they may lie, how much they weigh and pay, and each curse's look and numbers. Read by LandmarkLootSpawner
    /// (server placement), Remnant / AnomalousRemnant (every machine) and the systems the curses touch.
    /// </summary>
    [CreateAssetMenu(fileName = "AnomalousRemnants", menuName = "IRON MAW/Economy/Anomalous Remnants")]
    public class AnomalySettingsSO : ScriptableObject
    {
        [Serializable]
        public class TypeSettings
        {
            public AnomalyType Type;
            [Tooltip("Base tint and outline color.")]
            [ColorUsage(false, false)] public Color Color = Color.green;
            [Tooltip("Relative chance among the five types.")]
            [Min(0f)] public float Weight = 1f;
            [Tooltip("Weight of the item x this (a normal big Remnant x1).")]
            [Min(1f)] public float WeightScale = 1.6f;
            [Tooltip("Hover name (English key, translated by ru.txt).")]
            public string Name = "ANOMALOUS REMNANT";
            [Tooltip("One short line about the curse (English key).")]
            public string Effect = "";
        }

        [Serializable]
        public struct PrefabEntry
        {
            public Remnant Prefab;
            [Min(0f)] public float Weight;
        }

        [Header("How many (per leg)")]
        [Tooltip("First leg that may hold one (leg 0 is the tutorial).")]
        [SerializeField, Min(1)] private int _firstLeg = 1;
        [Tooltip("Anomalous Remnants per leg, inclusive range. One box in a huge forest is never found, so this is high.")]
        [SerializeField] private Vector2Int _count = new(10, 15);

        [Header("Where")]
        [Tooltip("Share of a leg's anomalies placed on landmark loot spots (any number per landmark); the rest lie in the forest.")]
        [SerializeField, Range(0f, 1f)] private float _landmarkShare = 0.25f;
        [Tooltip("Forest anomalies stop this far past the farthest landmark loot spot of the leg, m.")]
        [SerializeField, Min(0f)] private float _farBuffer = 20f;
        [Tooltip("Extra meters past the Danger tier (TrainProximityConfig) a spot must keep from every track tile.")]
        [SerializeField, Min(0f)] private float _dangerMargin = 10f;
        [Tooltip("Danger radius used when no TrainProximityConfig is found, m.")]
        [SerializeField, Min(0f)] private float _fallbackDangerRadius = 170f;
        [Tooltip("Big Remnants an anomaly may be. A spot holding a small Remnant gets one of these instead.")]
        [SerializeField] private PrefabEntry[] _prefabs = Array.Empty<PrefabEntry>();

        [Header("Value and carry")]
        [Tooltip("Altar value x this (rolled per item from its network id).")]
        [SerializeField] private Vector2 _valueMultiplier = new(3f, 5f);
        [Tooltip("Pickup always takes at least this hold, s.")]
        [SerializeField, Min(0f)] private float _pickupHoldSeconds = 2.5f;

        [Header("Look")]
        [SerializeField] private TypeSettings[] _types =
        {
            new() { Type = AnomalyType.Lure, Color = new Color(0.45f, 1f, 0.1f), WeightScale = 1.6f,
                    Name = "LURING REMNANT", Effect = "IN HAND: DRAWS THE HUNTER AND THE OWL." },
            new() { Type = AnomalyType.Drain, Color = new Color(1f, 0.88f, 0.05f), WeightScale = 1.6f,
                    Name = "DRAINING REMNANT", Effect = "ABOARD: THE BOILER BURNS FUEL FASTER." },
            new() { Type = AnomalyType.Beacon, Color = new Color(1f, 0.1f, 0.85f), WeightScale = 1.6f,
                    Name = "SIGNALING REMNANT", Effect = "ABOARD: THE THING CHASING THE CARRIER GETS FASTER." },
            new() { Type = AnomalyType.Cold, Color = new Color(0.25f, 0.95f, 1f), WeightScale = 2.6f,
                    Name = "COLD REMNANT", Effect = "IN HAND: WARMTH DRAINS FAST. VERY HEAVY." },
            new() { Type = AnomalyType.Sticky, Color = new Color(0.62f, 0.25f, 1f), WeightScale = 1.6f,
                    Name = "ADHESIVE REMNANT", Effect = "IN HAND: CANNOT BE RELEASED FOR 20 S OFF THE CARRIER." },
        };
        [Tooltip("Base color pulled toward the curse color by this share.")]
        [SerializeField, Range(0f, 1f)] private float _tint = 0.6f;
        [Tooltip("Outline fades out between these distances from the camera, m.")]
        [SerializeField] private Vector2 _outlineFade = new(80f, 100f);
        [Tooltip("Outline thickness in game pixels.")]
        [SerializeField, Range(1, 3)] private int _outlineThickness = 2;
        [Tooltip("Outline breathing: alpha swings between this and 1.")]
        [SerializeField, Range(0f, 1f)] private float _outlinePulseFloor = 0.55f;
        [Tooltip("Breaths per second (faster while the curse is active).")]
        [SerializeField] private Vector2 _outlinePulseHz = new(0.6f, 1.6f);
        [Tooltip("The curse color is scaled by this before the tint lerp (a brighter pull reads on dark items).")]
        [SerializeField, Min(0f)] private float _tintBrightness = 1.5f;
        [Tooltip("Flat self-glow of the item body in the curse color (PSX Lit _GlowColor, no keyword). Fogged like " +
                 "any surface. For scale: the SignalYellow coat's emission is 0.22. 0 = off.")]
        [SerializeField, Range(0f, 0.5f)] private float _glow = 0.25f;
        [Tooltip("Halo material (IRON MAW/Anomaly Halo, additive; lights nothing). Null = no halo.")]
        [SerializeField] private Material _haloMaterial;
        [Tooltip("Halo diameter = item bounds diameter x this.")]
        [SerializeField, Min(0.1f)] private float _haloScale = 1.25f;
        [Tooltip("Halo brightness while the curse sleeps / is active.")]
        [SerializeField] private Vector2 _haloIntensity = new(0.45f, 0.65f);
        [Tooltip("Mixer group of the loop (World SFX). Clip, volume and reach: AudioTuning.Anomalies.")]
        [SerializeField] private AudioMixerGroup _loopGroup;

        [Header("Carrier head sway (weaker than digging)")]
        [SerializeField, Min(0f)] private float _swayAmplitude = 0.014f;
        [SerializeField, Min(0.05f)] private float _swayHz = 0.32f;
        [SerializeField, Min(0f)] private float _swayRoll = 0.9f;

        [Header("Lure (green)")]
        [Tooltip("Hunter starts this long after the first pickup on a leg, s.")]
        [SerializeField] private Vector2 _hunterDelay = new(3f, 5f);
        [Tooltip("Gives up retrying a refused hunt (short trail, carrier home) after this, s.")]
        [SerializeField, Min(1f)] private float _hunterRetrySeconds = 40f;
        [Tooltip("Owl mark stays on a carrier this long after the drop, s.")]
        [SerializeField, Min(0f)] private float _owlMarkSeconds = 60f;
        [Tooltip("Grace of an owl visit the mark calls in (the count still plays), s.")]
        [SerializeField, Min(0f)] private float _owlGraceSeconds = 2f;

        [Header("Aboard (yellow, magenta)")]
        [SerializeField, Min(1f)] private float _fuelDrainMultiplier = 1.4f;
        [SerializeField, Min(1f)] private float _persecutorSpeedMultiplier = 1.15f;
        [Tooltip("An aboard curse stays on until the item has been off the train this long, s.")]
        [SerializeField, Min(0f)] private float _offTrainGraceSeconds = 5f;

        [Header("Cold (cyan)")]
        [SerializeField, Min(1f)] private float _heatLossMultiplier = 2.5f;

        [Header("Sticky (violet)")]
        [SerializeField, Min(0f)] private float _stickySeconds = 20f;

        public int FirstLeg => _firstLeg;
        public float LandmarkShare => _landmarkShare;
        public float FarBuffer => _farBuffer;
        public float DangerMargin => _dangerMargin;
        public float FallbackDangerRadius => _fallbackDangerRadius;
        public PrefabEntry[] Prefabs => _prefabs;
        public Vector2 ValueMultiplier => _valueMultiplier;
        public float PickupHoldSeconds => _pickupHoldSeconds;
        public float Tint => _tint;
        public Vector2 OutlineFade => _outlineFade;
        public int OutlineThickness => _outlineThickness;
        public float OutlinePulseFloor => _outlinePulseFloor;
        public Vector2 OutlinePulseHz => _outlinePulseHz;
        public float TintBrightness => _tintBrightness;
        public float Glow => _glow;
        public Material HaloMaterial => _haloMaterial;
        public float HaloScale => _haloScale;
        public Vector2 HaloIntensity => _haloIntensity;
        public AudioMixerGroup LoopGroup => _loopGroup;
        public float SwayAmplitude => _swayAmplitude;
        public float SwayHz => _swayHz;
        public float SwayRoll => _swayRoll;
        public Vector2 HunterDelay => _hunterDelay;
        public float HunterRetrySeconds => _hunterRetrySeconds;
        public float OwlMarkSeconds => _owlMarkSeconds;
        public float OwlGraceSeconds => _owlGraceSeconds;
        public float FuelDrainMultiplier => _fuelDrainMultiplier;
        public float PersecutorSpeedMultiplier => _persecutorSpeedMultiplier;
        public float OffTrainGraceSeconds => _offTrainGraceSeconds;
        public float HeatLossMultiplier => _heatLossMultiplier;
        public float StickySeconds => _stickySeconds;

        /// <summary>Settings of one type; a missing entry logs once and falls back to a neutral one.</summary>
        public TypeSettings For(AnomalyType type)
        {
            foreach (TypeSettings t in _types)
                if (t != null && t.Type == type) return t;
            Debug.LogError($"[{nameof(AnomalySettingsSO)}] {name} has no entry for {type}.", this);
            return new TypeSettings { Type = type };
        }

        /// <summary>How many anomalies leg <paramref name="leg"/> holds, from a uniform draw in [0,1).</summary>
        public int CountFor(int leg, float roll)
        {
            if (leg < _firstLeg) return 0;
            int min = Mathf.Max(0, _count.x), max = Mathf.Max(min, _count.y);
            return Mathf.Min(max, min + (int)(roll * (max - min + 1)));
        }

        /// <summary>Weighted type pick from a uniform draw in [0,1).</summary>
        public AnomalyType PickType(float roll)
        {
            float total = 0f;
            foreach (TypeSettings t in _types) if (t != null && t.Type != AnomalyType.None) total += t.Weight;
            if (total <= 0f) return AnomalyType.Lure;
            float pick = roll * total;
            foreach (TypeSettings t in _types)
            {
                if (t == null || t.Type == AnomalyType.None) continue;
                pick -= t.Weight;
                if (pick < 0f) return t.Type;
            }
            return _types[^1].Type;
        }

        /// <summary>Weighted big Remnant pick from a uniform draw in [0,1); null when the table is empty.</summary>
        public Remnant PickPrefab(float roll)
        {
            float total = 0f;
            foreach (PrefabEntry e in _prefabs) if (e.Prefab != null) total += e.Weight;
            if (total <= 0f) return null;
            float pick = roll * total;
            foreach (PrefabEntry e in _prefabs)
            {
                if (e.Prefab == null) continue;
                pick -= e.Weight;
                if (pick < 0f) return e.Prefab;
            }
            return null;
        }

#if UNITY_EDITOR
        public void EditorSetup(PrefabEntry[] prefabs, AudioMixerGroup loopGroup)
        {
            _prefabs = prefabs;
            _loopGroup = loopGroup;
        }

        public void EditorSetupLook(Material halo, float tint, Vector2 haloIntensity, float haloScale)
        {
            _haloMaterial = halo;
            _haloScale = haloScale;
            _tint = tint;
            _haloIntensity = haloIntensity;
        }
#endif
    }
}
