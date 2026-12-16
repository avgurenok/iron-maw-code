using System;
using UnityEngine;
using VolumetricFogAndMist2;

namespace Avgurenok.Gameplay
{
    /// <summary>Gameplay levers of a leg condition, on top of the route difficulty curve. Neutral values = no effect.</summary>
    [Serializable]
    public class LegConditionEffects
    {
        [Tooltip("Persecutor movement speed x this.")]
        [Min(0.1f)] public float PersecutorSpeed = 1f;

        [Header("Field loot (forest bonus layer, FieldLootSO.ConditionBonusCapacity)")]
        [Tooltip("Extra share of field loot in every band: 1 = twice as much.")]
        [Min(0f)] public float FieldLootBonus;
        [Tooltip("Extra share in the hook band only (grab from the moving train), added to the above.")]
        [Min(0f)] public float HookBandBonus;
        [Tooltip("Chance that a field-loot Remnant is swapped for a pick from the upgrade table.")]
        [Range(0f, 1f)] public float UpgradeChance;
        [Tooltip("Pricier (or heavier) Remnants a field-loot Remnant may become.")]
        public LandmarkLootEntry[] UpgradeTable = Array.Empty<LandmarkLootEntry>();

        [Header("Starfall")]
        [Tooltip("Anomalous Remnants falling from the sky during the leg, min..max.")]
        public Vector2Int Starfalls;

        [Header("MeatDogs (MeatDogDirector)")]
        [Tooltip("Herds attack a player on foot unprovoked (mating season).")]
        public bool DogsAggressive;
        [Tooltip("Chance a herd strikes back at whoever wounds it, instead of panicking. Ignored when DogsAggressive.")]
        [Range(0f, 1f)] public float DogRetaliateChance = 0.35f;
        [Tooltip("Extra dogs per herd (on top of route difficulty).")]
        [Range(0, 6)] public int DogHerdSizeBonus;
        [Tooltip("Herd spacing x this (below 1 = more herds).")]
        [Range(0.3f, 2f)] public float DogHerdSpacing = 1f;
    }

    /// <summary>Look and sound of a leg condition. Blended in with the street (StationSunGate level), out at stations.</summary>
    [Serializable]
    public class LegConditionLook
    {
        [Header("Sun")]
        [Tooltip("Sun intensity x this (0 = no sun).")]
        [Min(0f)] public float SunIntensity = 1f;
        [Tooltip("Sun color x this.")]
        public Color SunTint = Color.white;
        [Tooltip("Camera clear color on the street (alpha = how much it replaces the scene's sky).")]
        public Color Sky = new(0f, 0f, 0f, 0f);

        [Header("Fog (volumetric + distant)")]
        [Tooltip("Street fog profile of this condition; empty = the normal street profile.")]
        public VolumetricFogProfile FogProfile;

        [Header("Grade (summed over the other volume sources)")]
        public float ExposureEv;
        public float Temperature;
        public float Tint;
        public float Saturation;
        public float Contrast;
        [Tooltip("Vignette request (max-combined): 0 = the profile's own.")]
        [Range(0f, 1f)] public float Vignette;
        public Color VignetteColor = Color.black;
        [Tooltip("Frost sprite on the screen edges (HeatLossScreenFX), at least this much.")]
        [Range(0f, 1f)] public float FrostEdges;

        [Header("Weather")]
        [Tooltip("Snowfall density x this (PSXSnowfall).")]
        [Min(0f)] public float SnowDensity = 1f;
        [Tooltip("Wind/snow storm level at least this (0..1).")]
        [Range(0f, 1f)] public float StormFloor;
        [Tooltip("Mutes the Persecutor-driven storm (wind, tree sway, wind howl): storm x (1 - this). 1 = always calm.")]
        [Range(0f, 1f)] public float StormCut;
        [Tooltip("Visible breath of every player (BreathVaporFx).")]
        public bool BreathVapor;

        [Header("Items")]
        [Tooltip("Tint of every item except anomalous Remnants; alpha = strength.")]
        public Color ItemTint = new(1f, 1f, 1f, 0f);

        [Header("Sound (pooled world sounds)")]
        [Tooltip("Low-pass on 3D world sounds, Hz; 0 = none.")]
        [Min(0f)] public float SoundLowPassHz;
        [Tooltip("3D sound reach x this.")]
        [Range(0.2f, 1f)] public float SoundRange = 1f;
    }

    /// <summary>
    /// One leg condition ("moon"): rolled at a station, shown on the Route Advisory board, in force for the next leg.
    /// Gameplay multipliers apply on top of RouteDifficultySO; the environment blends in on the street. A new condition =
    /// a new asset in LegConditionSettingsSO plus, if it needs one, a small hook where its lever is read.
    /// </summary>
    [CreateAssetMenu(fileName = "LegCondition", menuName = "IRON MAW/Route/Leg Condition")]
    public class LegConditionSO : ScriptableObject
    {
        [Tooltip("Cheat and analytics name, lower case, no spaces.")]
        [SerializeField] private string _key = "normal";
        [Tooltip("Relative chance of the first sheet at a station (rerolls use the shuffle bag, not this).")]
        [SerializeField, Min(0f)] private float _weight = 1f;

        [Header("Sheet (English text, translated through ru.txt)")]
        [SerializeField] private string _title = "NORMAL DEPARTURE";
        [Tooltip("Clerical body, lines of at most 20 characters joined with \\n.")]
        [SerializeField, TextArea(3, 10)] private string _description = "NO DEVIATIONS\nREPORTED.";
        [SerializeField] private Color32 _paper = new(236, 226, 200, 255);
        [SerializeField] private Color32 _ink = new(40, 36, 32, 255);
        [Tooltip("Ink strength 0..1 (faded print).")]
        [SerializeField, Range(0.2f, 1f)] private float _inkStrength = 1f;
        [Tooltip("Frost crystals grow in from the sheet corners.")]
        [SerializeField] private bool _frostPattern;

        [SerializeField] private LegConditionEffects _effects = new();
        [SerializeField] private LegConditionLook _environment = new();

        public string Key => _key;
        public float Weight => _weight;
        public string Title => _title;
        public string Description => _description;
        public Color32 Paper => _paper;
        public Color32 Ink => _ink;
        public float InkStrength => _inkStrength;
        public bool FrostPattern => _frostPattern;
        public LegConditionEffects Effects => _effects ??= new LegConditionEffects();
        public LegConditionLook Environment => _environment ??= new LegConditionLook();

#if UNITY_EDITOR
        public void EditorSetup(string key, float weight, string title, string description, Color32 paper, Color32 ink,
            float inkStrength, bool frost)
        {
            _key = key;
            _weight = weight;
            _title = title;
            _description = description;
            _paper = paper;
            _ink = ink;
            _inkStrength = inkStrength;
            _frostPattern = frost;
        }
#endif
    }
}
