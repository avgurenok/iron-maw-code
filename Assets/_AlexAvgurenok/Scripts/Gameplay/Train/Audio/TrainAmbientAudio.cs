using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    public enum TrainAudioSpace { Interior = 0, Exterior = 1, Both = 2 }

    /// <summary>
    /// Everything a layer needs to resolve its own gain/pitch this frame. Computed once
    /// per frame by TrainAmbientAudio so all layers are guaranteed phase-consistent.
    /// </summary>
    public readonly struct TrainAmbientSignals
    {
        public readonly float SpeedRatio;     // |speed| / nominal — 0 stopped, 1 cruise, >1 boosted
        public readonly float HealthT;        // 1 = boiler healthy, 0 = dead
        public readonly float InteriorBlend;  // 1 = local listener inside the train
        public readonly float Wobble;         // -1..1 sick pitch drift, already scaled by illness
        public readonly float StumbleGain;    // 1 normally, dips to 0 during a mechanical stumble

        public readonly float MasterVolume;   // global multiplier over every layer
        public readonly float RangeScale;     // multiplier over every layer's authored min/max distance; 0 = silent

        public TrainAmbientSignals(float speedRatio, float healthT, float interiorBlend, float wobble, float stumbleGain, float masterVolume, float rangeScale)
        {
            MasterVolume = masterVolume;
            RangeScale = rangeScale;
            SpeedRatio = speedRatio;
            HealthT = healthT;
            InteriorBlend = interiorBlend;
            Wobble = wobble;
            StumbleGain = stumbleGain;
        }
    }

    /// <summary>
    /// One looping voice of the train. Its whole behaviour is two curves, so a new layer
    /// never needs code — only a clip and a curve shape. 🎚️
    /// </summary>
    [Serializable]
    public class TrainAmbientLayer
    {
        [SerializeField, RequiredValue] private AudioSource _source;

        [Tooltip("Interior: heard only inside the car (2D). Exterior: only outside (3D). Both: always.")]
        [SerializeField] private TrainAudioSpace _space = TrainAudioSpace.Interior;

        [Tooltip("Gain over speed. X = speed/nominal (0..1.6), Y = multiplier. " +
                 "Wheel clatter is 0 at rest, outside wind is nearly constant, the boiler plateaus.")]
        [SerializeField] private AnimationCurve _gainOverSpeed = AnimationCurve.Linear(0f, 0f, 1f, 1f);

        [Tooltip("Gain over boiler health. X = 1 healthy -> 0 dead. " +
                 "Invert the curve for layers that MUST emerge in the silence (wind, ice creak).")]
        [SerializeField] private AnimationCurve _gainOverHealth = AnimationCurve.Linear(0f, 0f, 1f, 1f);

        [Tooltip("Pitch at zero speed -> at nominal. The rail-joint rhythm must speed up or the link to speed " +
                 "doesn't read. Stay within 0.75..1.3; beyond that the effect becomes audible.")]
        [SerializeField] private Vector2 _pitchRestToNominal = new(1f, 1f);

        [Tooltip("How much this layer takes part in the 'sick' pitch wobble at low pressure.")]
        [SerializeField, Range(0f, 1f)] private float _sicknessWobble;

        [Tooltip("Whether the layer takes part in the train 'stumble'. Uncheck for wind and ice creak.")]
        [SerializeField] private bool _affectedByStumble = true;

        [Tooltip("Random constant pitch offset (+-) picked once per session. Layers sharing one clip drift apart " +
                 "instead of phase-locking into a comb-filtered drone. 0.01..0.02 is inaudible as a tuning change.")]
        [SerializeField, Range(0f, 0.05f)] private float _pitchDetune;

        private float _detune = 1f;

        private float _baseVolume = 1f;
        private bool _paused;
        private AudioRangeScale _range;

        public void Capture()
        {
            if (_source == null) return;
            _baseVolume = _source.volume;  // 🎚️ inspector value is the ceiling, never exceeded
            _range = new AudioRangeScale(_source);
            _source.loop = true;
            _source.volume = 0f;
            _detune = 1f + UnityEngine.Random.Range(-_pitchDetune, _pitchDetune);
            _source.Play();

            // Random phase: loops started in one frame from sample 0 stack sample-exact (comb filter, +6 dB).
            AudioClip clip = _source.clip;
            if (clip != null && clip.samples > 1) _source.timeSamples = UnityEngine.Random.Range(0, clip.samples - 1);
        }

        public void Apply(in TrainAmbientSignals s)
        {
            if (_source == null) return;

            float gain = _baseVolume * s.MasterVolume * ResolveSpaceGain(s.InteriorBlend)
                * Mathf.Max(0f, _gainOverSpeed.Evaluate(s.SpeedRatio))
                * Mathf.Max(0f, _gainOverHealth.Evaluate(s.HealthT))
                * (_affectedByStumble ? s.StumbleGain : 1f)
                * (s.RangeScale > 0f ? 1f : 0f);

            _range?.Apply(s.RangeScale);
            _source.volume = gain;
            _source.pitch = Mathf.LerpUnclamped(_pitchRestToNominal.x, _pitchRestToNominal.y, s.SpeedRatio)
                            * (1f + s.Wobble * _sicknessWobble) * _detune;

            UpdateVoiceBudget(gain);
        }

        public void Silence()
        {
            if (_source == null) return;
            _source.volume = 0f;
            _source.pitch = 1f;
        }

        private float ResolveSpaceGain(float interiorBlend) => _space switch
        {
            TrainAudioSpace.Interior => interiorBlend,
            TrainAudioSpace.Exterior => 1f - interiorBlend,
            _ => 1f,
        };

        // Pause instead of Stop: the loop keeps its phase, so a layer fading back in
        // doesn't restart the wheel rhythm from a random place. 🔁
        private void UpdateVoiceBudget(float gain)
        {
            bool shouldPause = gain <= 0.0005f;
            if (shouldPause == _paused) return;

            _paused = shouldPause;
            if (shouldPause) _source.Pause();
            else _source.UnPause();
        }
    }

    /// <summary>
    /// The train's own voice: every loop's gain and pitch derives from speed, boiler health and where the
    /// local listener stands. The engine masks the world, so as pressure dies the wind and ice flood in.
    /// This class exclusively owns volume/pitch on its layers; TrainWarmthAudio attenuates them at the mixer
    /// group level, so never write MixerParameter.TrainAmbient* from here.
    /// Fully local presentation derived from replicated NetworkVariables.
    /// </summary>
    [DefaultExecutionOrder(-80)]
    public class TrainAmbientAudio : MonoBehaviour
    {
        [Header("Refs")]
        [SerializeField, RequiredValue] private TrainAuthority _train;
        [SerializeField, RequiredValue] private TrainPressureSystem _pressure;

        [Header("Layers")]
        [Tooltip("Order doesn't matter. A layer is one loop plus two curves.")]
        [SerializeField] private TrainAmbientLayer[] _layers;

        [Tooltip("Master volume multiplier over all layers above (not the relief valve). Read live. 1 = as authored.")]
        [SerializeField, Range(0f, 1f)] private float _masterVolume = 1f;

        [Tooltip("Reach multiplier over every layer's and the relief valve's authored Min/Max Distance. Read live. " +
                 "1 = as authored on the AudioSource, 0.5 = half as far, 2 = twice as far, 0 = silent.")]
        [SerializeField, Range(0f, 2f)] private float _rangeScale = 0.5f;

        [Tooltip("Relief valve loop. Kept apart from the layers: it's a one-off overheat event with its own envelope, " +
                 "not a train state. Set its loudness with Relief Volume below, NOT the AudioSource Volume.")]
        [SerializeField] private AudioSource _reliefValveSource;

        [Header("Relief Valve")]
        [Tooltip("Relief valve hiss volume. The AudioSource Volume is overwritten every frame by the envelope, " +
                 "so this is the only knob. Read live, so it can be tweaked during play.")]
        [SerializeField, Range(0f, 1f)] private float _reliefVolume = 1f;

        [Header("Speed Signal")]
        [Tooltip("Speed treated as nominal (SpeedRatio = 1). Must match TrainAuthority.NominalSpeed.")]
        [SerializeField, Min(0.1f)] private float _nominalSpeedFallback = 10f;
        [Tooltip("Speed smoothing (1/s). Low values make the sound lag the train's jerks, which sells its mass.")]
        [SerializeField, Min(0.1f)] private float _speedSmoothing = 1.6f;

        [Header("Health Signal")]
        [Tooltip("Pressure at which the train sounds fully healthy. Set to about TrainPressureSystem's nominalPressure.")]
        [SerializeField, Range(1f, 100f)] private float _healthyPressure = 55f;
        [Tooltip("Pressure at which the train sound counts as dead.")]
        [SerializeField, Range(0f, 40f)] private float _deadPressure = 4f;
        [Tooltip("Health smoothing (1/s). Slower than speed: the boiler cools down, it doesn't click.")]
        [SerializeField, Min(0.05f)] private float _healthSmoothing = 0.5f;

        [Header("Sickness Wobble")]
        [Tooltip("Frequency of the 'sick' pitch wobble (Hz). Above 0.6 it reads as broken audio rather than wheezing.")]
        [SerializeField, Range(0.05f, 1f)] private float _wobbleFrequency = 0.32f;

        [Header("Stumble")]
        [Tooltip("How deep layer volume dips during a 'stumble' (0 = a full gap).")]
        [SerializeField, Range(0f, 1f)] private float _stumbleDepth = 0.12f;
        [SerializeField, Min(0.05f)] private float _stumbleAttack = 0.06f;
        [SerializeField, Min(0.05f)] private float _stumbleHold = 0.35f;
        [SerializeField, Min(0.05f)] private float _stumbleRelease = 0.9f;

        [Header("Listener")]
        [Tooltip("How often (s) to check whether the local player is inside.")]
        [SerializeField, Min(0.02f)] private float _spacePollInterval = 0.15f;
        [Tooltip("Interior/exterior transition smoothing (1/s). ~1.5 gives a soft transition over about a second.")]
        [SerializeField, Min(0.2f)] private float _spaceBlendSmoothing = 1.6f;

        /// <summary>|speed| / nominal, smoothed. 0 stopped, 1 cruise, up to ~1.6 boosted.</summary>
        public float SpeedRatio { get; private set; }

        /// <summary>1 = boiler healthy, 0 = dead. Smoothed — never step-changes.</summary>
        public float HealthT { get; private set; } = 1f;

        /// <summary>1 = local listener inside the train, smoothed across the threshold.</summary>
        public float InteriorBlend { get; private set; }

        /// <summary>True once a local player has been resolved at least once.</summary>
        public bool HasLocalListener => _listener != null;

        private enum StumblePhase { Idle = 0, Attack = 1, Hold = 2, Release = 3 }

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private Transform _listener;
        private float _spacePollTimer;
        private bool _spaceInitialized;

        private float _wobbleSeed;
        private float _stumbleGain = 1f;
        private StumblePhase _stumblePhase = StumblePhase.Idle;
        private float _stumbleTimer;

        private float _reliefTarget;
        private bool _signalsPrimed;
        private AudioRangeScale _reliefRange;

        private const float ReliefFadeRate = 6f;

        private void Awake()
        {
            _wobbleSeed = UnityEngine.Random.Range(0f, 1000f);

            foreach (var layer in _layers) layer?.Capture();

            if (_reliefValveSource != null)
            {
                // Unlike layers, the ceiling comes from _reliefVolume (read every frame), not AudioSource.volume.
                _reliefRange = new AudioRangeScale(_reliefValveSource);
                _reliefValveSource.loop = true;
                _reliefValveSource.volume = 0f;
                _reliefValveSource.Play();
            }
        }

        private void Update()
        {
            TickListenerSpace();

            // An unspawned pressure system reads constructor defaults (75 bar, Normal): stay silent until the
            // real value lands, then snap health so a zero-pressure start never plays a healthy engine fading out.
            if (!TryPrimeSignals())
            {
                foreach (var layer in _layers) layer?.Silence();
                if (_reliefValveSource != null) _reliefValveSource.volume = 0f;
                return;
            }

            TickSignals();
            TickStumble();
            TickReliefValve();

            var signals = new TrainAmbientSignals(SpeedRatio, HealthT, InteriorBlend, ComputeWobble(), _stumbleGain, _masterVolume, _rangeScale);
            foreach (var layer in _layers) layer?.Apply(signals);
        }

        private void OnDisable()
        {
            foreach (var layer in _layers) layer?.Silence();
            if (_reliefValveSource != null) _reliefValveSource.volume = 0f;
        }

        private bool TryPrimeSignals()
        {
            if (_signalsPrimed) return true;
            if (_pressure == null || !_pressure.IsSpawned) return false;

            _signalsPrimed = true;
            HealthT = RawHealth();
            SpeedRatio = RawSpeed();
            return true;
        }

        private float RawSpeed()
        {
            float nominal = _train != null ? Mathf.Max(0.1f, _train.NominalSpeed) : _nominalSpeedFallback;
            return _train != null ? Mathf.Abs(_train.CurrentSpeed) / nominal : 0f;
        }

        private float RawHealth() => _pressure != null
            ? Mathf.InverseLerp(_deadPressure, _healthyPressure, _pressure.CurrentPressure)
            : 1f;

        private void TickSignals()
        {
            SpeedRatio = Damp(SpeedRatio, RawSpeed(), _speedSmoothing);
            HealthT = Damp(HealthT, RawHealth(), _healthSmoothing);
        }


        // Perlin, not Random: the drift must CRAWL. A per-frame jump reads as a broken
        // pitch fader; a slow crawl reads as a machine struggling to hold its breath. 🫁
        private float ComputeWobble()
        {
            float illness = 1f - HealthT;
            if (illness <= 0.001f) return 0f;

            float noise = Mathf.PerlinNoise(_wobbleSeed, Time.time * _wobbleFrequency) * 2f - 1f;
            return noise * illness;
        }

        private static float Damp(float current, float target, float rate) =>
            Mathf.Lerp(current, target, 1f - Mathf.Exp(-rate * Time.deltaTime));

        private void TickListenerSpace()
        {
            _spacePollTimer -= Time.deltaTime;
            if (_spacePollTimer <= 0f)
            {
                _spacePollTimer = _spacePollInterval;
                ResolveListenerIfNeeded();
            }

            if (_listener == null || _train == null) return;

            float target = _train.IsInsideAnyBoardingZone(_listener.position) ? 1f : 0f;

            if (!_spaceInitialized)
            {
                _spaceInitialized = true;
                InteriorBlend = target;  // ⚡ first valid read snaps, no fade through a wrong state
                return;
            }

            InteriorBlend = Damp(InteriorBlend, target, _spaceBlendSmoothing);
        }

        /// <summary>
        /// The LOCAL player specifically — TryGetFirst returns whoever registered first, which on
        /// a 4-player client is usually somebody else's body. 🔍
        /// </summary>
        private void ResolveListenerIfNeeded()
        {
            if (_listener != null) return;

            foreach (var container in _registry.Value.GetAll<PlayerComponentsContainer>())
            {
                if (container == null || !container.IsOwner) continue;
                _listener = container.transform;
                return;
            }
        }

        /// <summary>
        /// A hard mechanical hiccup: the rhythm cuts out for a fraction of a second and comes
        /// back. Fear comes from habituation violation, so this must stay rare and must NOT
        /// be granted its own warning — it IS the warning. Driven by TrainVoiceAudio (server
        /// scheduled, broadcast) so the whole crew flinches on the same frame. 🫨
        /// </summary>
        public void TriggerStumble()
        {
            _stumblePhase = StumblePhase.Attack;
            _stumbleTimer = _stumbleAttack;
        }

        private void TickStumble()
        {
            if (_stumblePhase == StumblePhase.Idle)
            {
                _stumbleGain = 1f;
                return;
            }

            _stumbleTimer -= Time.deltaTime;

            switch (_stumblePhase)
            {
                case StumblePhase.Attack:
                    _stumbleGain = Mathf.Lerp(_stumbleDepth, 1f, Mathf.Clamp01(_stumbleTimer / _stumbleAttack));
                    if (_stumbleTimer <= 0f) AdvanceStumble(StumblePhase.Hold, _stumbleHold);
                    break;
                case StumblePhase.Hold:
                    _stumbleGain = _stumbleDepth;
                    if (_stumbleTimer <= 0f) AdvanceStumble(StumblePhase.Release, _stumbleRelease);
                    break;
                case StumblePhase.Release:
                    _stumbleGain = Mathf.Lerp(1f, _stumbleDepth, Mathf.Clamp01(_stumbleTimer / _stumbleRelease));
                    if (_stumbleTimer <= 0f) AdvanceStumble(StumblePhase.Idle, 0f);
                    break;
            }
        }

        private void AdvanceStumble(StumblePhase next, float duration)
        {
            _stumblePhase = next;
            _stumbleTimer = duration;
            if (next == StumblePhase.Idle) _stumbleGain = 1f;
        }

        private void TickReliefValve()
        {
            if (_reliefValveSource == null || _pressure == null) return;

            _reliefRange?.Apply(_rangeScale);
            _reliefTarget = _pressure.IsReliefValveOpen && _rangeScale > 0f ? Mathf.Clamp01(_reliefVolume) : 0f;
            _reliefValveSource.volume = Damp(_reliefValveSource.volume, _reliefTarget, ReliefFadeRate);
        }

#if UNITY_EDITOR

        [Sirenix.OdinInspector.ShowInInspector, Sirenix.OdinInspector.ReadOnly]
        [Sirenix.OdinInspector.PropertyOrder(20)]
        private string LiveSignals => Application.isPlaying
            ? $"speed {SpeedRatio:0.00} · health {HealthT:0.00} · inside {InteriorBlend:0.00} · stumble {_stumbleGain:0.00}"
            : "—";

#endif
    }
}