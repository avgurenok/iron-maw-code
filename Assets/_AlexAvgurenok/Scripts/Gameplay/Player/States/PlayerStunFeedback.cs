using Avgurenok.API;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The one place a stun becomes feedback on the victim's machine: black screen, heavy breath and camera shake.
    /// Also hosts the local player's shake stack used by <see cref="CameraShake"/>: every impulse is independent and
    /// they ADD (capped), so overlapping sources reinforce each other instead of the strongest one winning.
    ///
    /// Impulse envelope is logarithmic: <c>1 - ln(1 + k t) / ln(1 + k)</c> for t in 0..1, so most of it is gone early.
    /// Each impulse shakes position (m) and roll (deg, proportional to amplitude).
    /// </summary>
    public class PlayerStunFeedback : MonoBehaviour, ICameraEffectSource
    {
        [SerializeField, RequiredValue] private CameraEffectsCompositor _compositor;
        [SerializeField, RequiredValue] private PlayerBreathAudio _breath;

        [Header("Shake")]
        [SerializeField, Min(1f)] private float _shakeFrequency = 30f;

        [Tooltip("Log-envelope steepness. Higher = sharper early drop, longer faint tail.")]
        [SerializeField, Min(1f)] private float _decaySteepness = 20f;

        [Tooltip("Camera roll (deg) per meter of impulse amplitude. Roll sells hits far better than offset alone.")]
        [SerializeField, Min(0f)] private float _rollDegreesPerMeter = 45f;

        [Tooltip("Cap on the summed impulse amplitude (m), so a pile-up never throws the camera through walls.")]
        [SerializeField, Min(0.01f)] private float _maxTotalAmplitude = 0.35f;

        [Header("Stun")]
        [Tooltip("Multiplier on every StunProfile shake (damage / stun hits).")]
        [SerializeField, Min(0f)] private float _stunShakeMultiplier = 2f;

        [Header("Train ride rumble")]
        [Tooltip("Rumble amplitude (m) at the Carrier's max speed. Scales linearly with speed.")]
        [SerializeField, Min(0f)] private float _rideAmplitudeAtMax = 0.012f;

        [Tooltip("Rumble frequency (noise units/s): low = heavy rolling sway, not buzz.")]
        [SerializeField, Min(0.1f)] private float _rideFrequency = 7f;

        [Tooltip("Carrier speed (m/s) that gives full rumble.")]
        [SerializeField, Min(0.1f)] private float _rideFullSpeed = 25f;

        [Tooltip("Hard braking: shake (m) at the deceleration below. Every passenger feels it.")]
        [SerializeField, Min(0f)] private float _brakeAmplitude = 0.06f;

        [Tooltip("Deceleration (m/s^2) that gives full brake shake; it starts at a third of this.")]
        [SerializeField, Min(0.1f)] private float _brakeFullDeceleration = 3f;

        [Header("Cold shiver")]
        [Tooltip("Warmth fraction where shivering starts.")]
        [SerializeField, Range(0f, 1f)] private float _shiverStartWarmth = 0.4f;

        [Tooltip("Shiver (m) at zero warmth.")]
        [SerializeField, Min(0f)] private float _shiverAmplitudeAtZero = 0.03f;

        [SerializeField, Min(0.1f)] private float _shiverFrequency = 22f;

        [Header("Frost anomaly")]
        [Tooltip("Constant tremor (m) while standing inside a frost anomaly zone.")]
        [SerializeField, Min(0f)] private float _frostZoneAmplitude = 0.012f;

        [SerializeField, Min(0.1f)] private float _frostZoneFrequency = 14f;

        [Header("Digging head sway")]
        [Tooltip("Side-to-side head sway (m) while clearing a track blockage by hand. Slow, like shaking the head.")]
        [SerializeField, Min(0f)] private float _digSwayAmplitude = 0.035f;
        [Tooltip("Sway cycles per second.")]
        [SerializeField, Min(0.05f)] private float _digSwayHz = 0.55f;
        [Tooltip("Roll (degrees) at the sway peak.")]
        [SerializeField, Min(0f)] private float _digSwayRoll = 2.2f;
        [Tooltip("Blend in/out per second.")]
        [SerializeField, Min(0.1f)] private float _digSwayBlend = 2.5f;

        /// <summary>Owner: set while this player digs (TrackBlockage). Blends the slow head sway in and out.</summary>
        public bool Digging { get; set; }
        private float _digSwayWeight;

        // Carrying an anomalous Remnant: the same sway shape, weaker and slower (AnomalySettingsSO).
        private object _anomalySwaySource;
        private float _anomalySwayAmplitude, _anomalySwayHz, _anomalySwayRoll, _anomalySwayWeight;

        /// <summary>Owner: a carried anomalous Remnant starts its mild constant head sway.</summary>
        public void SetAnomalySway(object source, float amplitude, float hz, float roll)
        {
            _anomalySwaySource = source;
            _anomalySwayAmplitude = amplitude;
            _anomalySwayHz = hz;
            _anomalySwayRoll = roll;
        }

        /// <summary>Owner: stops the sway if <paramref name="source"/> started it.</summary>
        public void ClearAnomalySway(object source)
        {
            if (ReferenceEquals(_anomalySwaySource, source)) _anomalySwaySource = null;
        }

        public Vector3 ShakeOffset { get; private set; }
        public float LeanRollDegrees { get; private set; }
        public float FOVDeltaDegrees => 0f;

        private struct Impulse
        {
            public float Amplitude, Duration, Start, Frequency, SeedX, SeedY, SeedR;
            public bool Smooth;
        }

        private float _lastTrainSpeed = -1f;
        private float _smoothedDeceleration;

        private const int MaxImpulses = 24;
        private readonly List<Impulse> _impulses = new(MaxImpulses);
        private float _rideSeedX, _rideSeedY, _rideSeedR;
        private PlayerComponentsContainer _player;
        private TrainAuthority _train;

        private void Awake()
        {
            _rideSeedX = Random.Range(0f, 1000f);
            _rideSeedY = Random.Range(0f, 1000f);
            _rideSeedR = Random.Range(0f, 1000f);
            _player = PlayerComponentsContainer.Of(this);
        }

        private void OnEnable() => _compositor.Register(this);

        private void OnDisable()
        {
            _compositor.Unregister(this);
            if (CameraShake.LocalReceiver == this) CameraShake.LocalReceiver = null;
            ShakeOffset = Vector3.zero;
            LeanRollDegrees = 0f;
            _impulses.Clear();
        }

        /// <summary>Owner only. Darkens the screen, starts heavy breath and shakes the camera.</summary>
        public void Play(StunProfile profile)
        {
            ScreenStunFX.Play(profile.FadeSeconds, profile.HoldSeconds, profile.Darkness);
            _breath.PulseStun(profile.BreathSeconds);
            Shake(profile.ShakeAmplitude * _stunShakeMultiplier, profile.ShakeSeconds * 1.3f, 24f);
        }

        /// <summary>Owner only. Adds an independent impulse; it sums with whatever is already shaking.</summary>
        /// <param name="smooth">Fade evenly over the whole duration instead of the sharp log drop (long rumbles).</param>
        public void Shake(float amplitude, float seconds, float frequency = 0f, bool smooth = false)
        {
            if (amplitude <= 0f) return;
            if (_impulses.Count >= MaxImpulses) _impulses.RemoveAt(0);
            _impulses.Add(new Impulse
            {
                Amplitude = amplitude,
                Duration = Mathf.Max(0.05f, seconds),
                Start = Time.unscaledTime,
                Frequency = frequency > 0f ? frequency : _shakeFrequency,
                SeedX = Random.Range(0f, 1000f),
                SeedY = Random.Range(0f, 1000f),
                SeedR = Random.Range(0f, 1000f),
                Smooth = smooth,
            });
        }

        private float Envelope(in Impulse impulse, float now)
        {
            float t = (now - impulse.Start) / impulse.Duration;
            if (t >= 1f) return -1f;
            if (impulse.Smooth) return 1f - Mathf.SmoothStep(0f, 1f, t);
            return 1f - Mathf.Log(1f + _decaySteepness * t) / Mathf.Log(1f + _decaySteepness);
        }

        private static float Noise(float seed, float t) => Mathf.PerlinNoise(seed, t) * 2f - 1f;

        private void Update()
        {
            bool isLocal = _player != null && _player.IsSpawned && _player.IsOwner;
            if (isLocal) { CameraShake.LocalReceiver = this; CameraShake.EnsureHandler(); }

            float now = Time.unscaledTime;
            Vector3 offset = Vector3.zero;
            float roll = 0f;
            float total = 0f;

            for (int i = _impulses.Count - 1; i >= 0; i--)
            {
                Impulse impulse = _impulses[i];
                float envelope = Envelope(impulse, now);
                if (envelope < 0f) { _impulses.RemoveAt(i); continue; }

                float amplitude = impulse.Amplitude * envelope;
                float t = now * impulse.Frequency;
                offset += new Vector3(Noise(impulse.SeedX, t), Noise(impulse.SeedY, t), 0f) * amplitude;
                roll += Noise(impulse.SeedR, t) * amplitude * _rollDegreesPerMeter;
                total += amplitude;
            }

            if (total > _maxTotalAmplitude)
            {
                float k = _maxTotalAmplitude / total;
                offset *= k;
                roll *= k;
            }

            // Dead and ghost: no continuous shake (cold shiver, frost zone, rumble, sways); warmth stays at 0 after a freeze.
            if (isLocal && !_player.Health.IsDead)
            {
                AddRideRumble(now, ref offset, ref roll);
                AddColdShiver(now, ref offset, ref roll);
                AddDigSway(now, ref offset, ref roll);
                AddAnomalySway(now, ref offset, ref roll);
            }

            ShakeOffset = offset;
            LeanRollDegrees = roll;
        }

        // Passive low-frequency sway while aboard a moving Carrier; stronger with speed.
        private void AddRideRumble(float now, ref Vector3 offset, ref float roll)
        {
            if (_player.TrainPassenger == null || !_player.TrainPassenger.IsOnTrain.Value)
            {
                _lastTrainSpeed = -1f;
                _smoothedDeceleration = 0f;
                return;
            }
            if (_train == null && !(ServiceLocator.TryResolve(out IRuntimeRegistry registry) && registry.TryGetFirst(out _train))) return;

            float speed = Mathf.Abs(_train.CurrentSpeed);
            TrackBraking(speed);

            float speed01 = Mathf.Clamp01(speed / _rideFullSpeed);
            if (speed01 > 0.01f)
            {
                float amplitude = _rideAmplitudeAtMax * speed01;
                float t = now * _rideFrequency;
                offset += new Vector3(Noise(_rideSeedX, t) * 0.6f, Noise(_rideSeedY, t), 0f) * amplitude;
                roll += Noise(_rideSeedR, t * 0.5f) * amplitude * _rollDegreesPerMeter * 0.5f;
            }

            float brake01 = Mathf.InverseLerp(_brakeFullDeceleration / 3f, _brakeFullDeceleration, _smoothedDeceleration);
            if (brake01 > 0f && speed > 0.5f)
                AddTremor(now, _brakeAmplitude * brake01, 18f, 3f, ref offset, ref roll);
        }

        // Deceleration from the (client-smoothed) speed, smoothed again so frame noise never reads as braking.
        private void TrackBraking(float speed)
        {
            float dt = Time.deltaTime;
            if (_lastTrainSpeed >= 0f && dt > 0f)
            {
                float deceleration = Mathf.Max(0f, (_lastTrainSpeed - speed) / dt);
                _smoothedDeceleration = Mathf.Lerp(_smoothedDeceleration, deceleration, 1f - Mathf.Exp(-4f * dt));
            }
            _lastTrainSpeed = speed;
        }

        // Shivering from cold (rises as warmth drains, strong at zero) plus the frost anomaly tremor.
        private void AddColdShiver(float now, ref Vector3 offset, ref float roll)
        {
            PlayerWarmth warmth = _player.Warmth;
            if (warmth != null && _shiverStartWarmth > 0f)
            {
                float cold = Mathf.InverseLerp(_shiverStartWarmth, 0f, warmth.Normalized);
                if (cold > 0f) AddTremor(now, _shiverAmplitudeAtZero * cold * cold, _shiverFrequency, 5f, ref offset, ref roll);
            }

            if (_frostZoneAmplitude <= 0f) return;
            Vector3 position = transform.position;
            foreach (FrostAnomalyZone zone in FrostAnomalyZone.All)
            {
                if (zone == null || !zone.ContainsPlanar(position)) continue;
                AddTremor(now, _frostZoneAmplitude, _frostZoneFrequency, 7f, ref offset, ref roll);
                break;
            }
        }

        private void AddDigSway(float now, ref Vector3 offset, ref float roll)
        {
            _digSwayWeight = Mathf.MoveTowards(_digSwayWeight, Digging ? 1f : 0f, _digSwayBlend * Time.unscaledDeltaTime);
            if (_digSwayWeight <= 0f) return;
            AddSway(now, _digSwayWeight, _digSwayAmplitude, _digSwayHz, _digSwayRoll, ref offset, ref roll);
        }

        private void AddAnomalySway(float now, ref Vector3 offset, ref float roll)
        {
            _anomalySwayWeight = Mathf.MoveTowards(_anomalySwayWeight, _anomalySwaySource != null ? 1f : 0f, _digSwayBlend * Time.unscaledDeltaTime);
            AddSway(now, _anomalySwayWeight, _anomalySwayAmplitude, _anomalySwayHz, _anomalySwayRoll, ref offset, ref roll);
        }

        private static void AddSway(float now, float weight, float amplitude, float hz, float rollDegrees, ref Vector3 offset, ref float roll)
        {
            if (weight <= 0f) return;
            float w = Mathf.SmoothStep(0f, 1f, weight);
            float s = Mathf.Sin(now * hz * Mathf.PI * 2f);
            offset += new Vector3(s * amplitude, -Mathf.Abs(s) * amplitude * 0.4f, 0f) * w;
            roll += -s * rollDegrees * w;
        }

        private void AddTremor(float now, float amplitude, float frequency, float seedShift, ref Vector3 offset, ref float roll)
        {
            float t = now * frequency;
            offset += new Vector3(Noise(_rideSeedX + seedShift * 31f, t), Noise(_rideSeedY + seedShift * 17f, t), 0f) * amplitude;
            roll += Noise(_rideSeedR + seedShift * 13f, t) * amplitude * _rollDegreesPerMeter * 0.6f;
        }
    }
}
