using System;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Local look and sound of the leg condition in force, on every machine: grade and vignette (a volume source of the
    /// local player's compositor), the frost-edge floor, world-sound weather, snow and storm floor, the item tint and
    /// frosty breath. Sun, sky and fog profile are StationSunGate's (it owns them); everything here rides its street
    /// level, so a station is never touched. Lives on RunSystems/Route next to LegConditionDirector.
    /// </summary>
    public class LegConditionEnvironment : MonoBehaviour, IRuntimable, IGlobalVolumeEffectSource
    {
        [Tooltip("Frosty breath look and physics (shared smoke setup).")]
        [SerializeField] private SmokePuffProfileSO _breathProfile;
        [Tooltip("Seconds between two breaths of one player, min..max.")]
        [SerializeField] private Vector2 _breathInterval = new(2.6f, 4f);
        [Tooltip("Street level above which the item tint and breath switch on (they do not blend).")]
        [SerializeField, Range(0.05f, 0.95f)] private float _switchLevel = 0.5f;

        [Tooltip("Seconds the cold vignette takes to ease out while the train warms the local player (and back in outside).")]
        [SerializeField, Min(0.1f)] private float _warmFadeSeconds = 2f;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly ItemConditionTint _tint = new();
        private StationSunGate _sunGate;
        private RuntimeSet<PlayerComponentsContainer> _players;
        private GlobalVolumeCompositor _compositor;
        private PlayerComponentsContainer _compositorOwner;
        private BreathVapor _breath;
        private float _cold = 1f; // 1 = outside in the cold, 0 = warming in the train

        /// <summary>0..1 how much of the condition shows right now (the street level while one is in force).</summary>
        public float Weight { get; private set; }

        public float ExposureEvDelta { get; private set; }
        public float LensDistortionDelta => 0f;
        public float TemperatureDelta { get; private set; }
        public float TintDelta { get; private set; }
        public float SaturationDelta { get; private set; }
        public float ContrastDelta { get; private set; }
        public float FogAttenuationMultiplier => 1f;
        public float VignetteIntensity { get; private set; }
        public Color VignetteColor { get; private set; } = Color.black;
        public bool VignetteIsAmbient => true;
        public float VignetteAmbientBlend { get; private set; }

        /// <summary>Frost sprite floor on the screen edges (HeatLossScreenFX reads it).</summary>
        public float FrostEdges { get; private set; }
        public bool ItemTintActive => _tint.IsActive;
        public int BreathingPlayers => _breath != null ? _breath.Count : 0;

        private void Awake() => _sunGate = RunSystems.Find<StationSunGate>(this);

        private void OnEnable()
        {
            _registry.Value.Register(this);
            _players = _registry.Value.Set<PlayerComponentsContainer>();
        }

        private void OnDisable()
        {
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            _players?.Dispose();
            _players = null;
            Release();
        }

        private void Update()
        {
            LegConditionLook env = Resolve(out float weight);
            Weight = weight;
            ApplyGrade(env, weight);
            ApplyWorld(env, weight);
        }

        private LegConditionLook Resolve(out float weight)
        {
            weight = 0f;
            if (_sunGate == null) return null;
            LegConditionLook env = _sunGate.ConditionEnvironment;
            if (env != null) weight = _sunGate.StreetLevel;
            return env;
        }

        private void ApplyGrade(LegConditionLook env, float w)
        {
            bool on = env != null && w > 0.001f;
            ExposureEvDelta = on ? env.ExposureEv * w : 0f;
            TemperatureDelta = on ? env.Temperature * w : 0f;
            TintDelta = on ? env.Tint * w : 0f;
            SaturationDelta = on ? env.Saturation * w : 0f;
            ContrastDelta = on ? env.Contrast * w : 0f;
            VignetteIntensity = on ? env.Vignette : 0f;
            VignetteColor = on ? env.VignetteColor : Color.black;
            float cold = TickCold(); // always ticks, so a station never leaves it stale
            VignetteAmbientBlend = on ? w * cold : 0f;
            FrostEdges = on ? env.FrostEdges * w : 0f;
            BindCompositor();
        }

        /// <summary>Eases the cold look out while the train (or a station) warms the local player, and back in outside.</summary>
        private float TickCold()
        {
            PlayerWarmth warmth = _compositorOwner != null ? _compositorOwner.Warmth : null;
            float target = warmth != null && warmth.IsWarming ? 0f : 1f;
            _cold = Mathf.MoveTowards(_cold, target, Time.deltaTime / _warmFadeSeconds);
            return _cold * _cold * (3f - 2f * _cold);
        }

        private void ApplyWorld(LegConditionLook env, float w)
        {
            bool on = env != null && w > 0.001f;
            AcousticWeather.LowPassHz = on && env.SoundLowPassHz > 0f ? Mathf.Lerp(22000f, env.SoundLowPassHz, w) : 0f;
            AcousticWeather.RangeCut = on ? (1f - env.SoundRange) * w : 0f;
            WeatherOverrides.SnowDensityBoost = on ? (env.SnowDensity - 1f) * w : 0f;
            WeatherOverrides.StormFloor = on ? env.StormFloor * w : 0f;
            WeatherOverrides.StormCut = on ? env.StormCut * w : 0f;

            bool switched = on && w >= _switchLevel;
            if (switched && env.ItemTint.a > 0.001f) _tint.Apply(env.ItemTint);
            else if (_tint.IsActive) _tint.Clear();
            _tint.Tick();

            if (switched && env.BreathVapor && _breathProfile != null && _players != null)
            {
                _breath ??= new BreathVapor(_breathProfile, _breathInterval);
                _breath.Tick(_players.Items);
            }
            else if (_breath != null)
            {
                _breath.Dispose();
                _breath = null;
            }
        }

        /// <summary>Registers with the local player's compositor (players spawn in any order).</summary>
        private void BindCompositor()
        {
            if (_compositor != null && _compositorOwner != null && _compositorOwner.IsSpawned) return;
            if (_compositor != null) _compositor.Unregister(this);
            _compositor = null;
            _compositorOwner = null;
            if (_players == null) return;
            foreach (PlayerComponentsContainer p in _players.Items)
            {
                if (p == null || !p.IsSpawned || !p.IsOwner || !p.IsLocalPlayer) continue;
                _compositor = p.GetComponentInChildren<GlobalVolumeCompositor>(true);
                _compositorOwner = p;
                if (_compositor != null) _compositor.Register(this);
                return;
            }
        }

        private void Release()
        {
            if (_compositor != null) _compositor.Unregister(this);
            _compositor = null;
            _compositorOwner = null;
            _tint.Clear();
            _breath?.Dispose();
            _breath = null;
            AcousticWeather.LowPassHz = 0f;
            AcousticWeather.RangeCut = 0f;
            WeatherOverrides.SnowDensityBoost = 0f;
            WeatherOverrides.StormFloor = 0f;
            WeatherOverrides.StormCut = 0f;
        }

#if UNITY_EDITOR
        public void EditorSetup(SmokePuffProfileSO breath) => _breathProfile = breath;
#endif
    }
}
