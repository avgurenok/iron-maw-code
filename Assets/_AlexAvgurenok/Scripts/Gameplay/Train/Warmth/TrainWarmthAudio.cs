using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Audio half of "losing the train's warmth". Everything here is LOCAL to one client.
    ///
    /// Why exposed mixer parameters and never snapshots:
    /// VoidDreadDirector owns Clean/Corrupted/Critical snapshot blending exclusively and
    /// re-asserts it every 80 ms — any TransitionToSnapshot from here would be erased almost
    /// immediately. Exposed parameters are the opposite: once written via SetFloat, snapshots
    /// permanently lose control of that parameter. That is our isolation guarantee AND a trap —
    /// only ever expose parameters on the NEW warmth groups, never one a snapshot animates.
    ///
    /// Why the mixer and not TrainAmbientAudio.volume:
    /// TrainAmbientAudio writes AudioSource.volume every frame during its interior/exterior
    /// cross-fade. A second writer would fight it exactly at the moment the player jumps off
    /// the train. So its sources are attenuated at the GROUP level and that class is untouched.
    ///
    /// Layers:
    ///   Chill   — the train loses its low end (highpass).
    ///   Dim     — world muffles and dims.
    ///   Severed — the world drops out of the mix entirely; only body and the rail compass stay.
    ///   Crossing — a discrete ear-pop in both directions. The only thing that teaches the line.
    ///   Silence — a hard 2-4 s hole on entering the severed tier. The loudest sound available. 🔇
    ///
    /// World bus vs body bus:
    /// Everything this class ATTENUATES lives on the world bus. Everything it PLAYS (crossing
    /// pops, severance signature, breath, rail compass) lives on the body bus and is deliberately
    /// exempt. The rule generalises: the world can go silent, the body never does — that contrast
    /// is the entire effect. A cue routed to the world bus would be muffled by its own announcement.
    /// </summary>
    [DefaultExecutionOrder(120)] // after TrainWarmthDirector (-90)
    public class TrainWarmthAudio : MonoBehaviour
    {
        [Header("Refs")]
        [Tooltip("Director on the SAME prefab. Direct reference, not the registry; see TrainWarmthDirector.IsLocalAuthority. " +
                 "Via the registry all four instances on this client would find one director and write to one mixer.")]
        [SerializeField, RequiredValue] private TrainWarmthDirector _director;

        [Tooltip("Rail-joint rhythm loop: the lifeline to the train. 3D, directional, heavily filtered. " +
                 "Route it to a group OUTSIDE the world bus, or tier 3 silence eats the player's only compass.")]
        [SerializeField, RequiredValue] private AudioSource _railCompassSource;

        [Header("Mixer: World Bus (attenuation + lowpass)")]
        [Tooltip("World bus volume (dB). A SEPARATE group above the existing SFX, not the parameter the " +
                 "settings menu drives, or the player's slider would appear broken.")]
        [SerializeField] private MixerParameter _worldBusVolumeParameter;

        [Tooltip("Lowpass Simple cutoff (Hz) on the world bus.")]
        [SerializeField] private MixerParameter _worldBusLowpassParameter;

        [Header("Mixer: Train Ambient Bus")]
        [Tooltip("Highpass Simple cutoff (Hz) on the train ambient group. Removes the low end: the train " +
                 "gets thinner, not quieter.")]
        [SerializeField] private MixerParameter _trainAmbientHighpassParameter;

        [Tooltip("Train ambient group volume (dB).")]
        [SerializeField] private MixerParameter _trainAmbientVolumeParameter;

        [Header("Ghost")]
        [Tooltip("World bus low-pass cutoff (Hz) while the local player is a ghost: the living world, slightly muffled.")]
        [SerializeField, Range(500f, 22000f)] private float _ghostWorldLowpassHz = 2800f;

        [Header("Leg Condition Weather")]
        [Tooltip("Seconds to fade the weather low-pass (AcousticWeather, whiteout) in/out when stepping off/onto the train.")]
        [SerializeField, Min(0.01f)] private float _weatherFadeSeconds = 0.4f;

        [Header("World Bus Targets")]
        [Tooltip("Authored world bus baseline (dB) at chillT=dimT=severedT=0, i.e. the value set on the Audio Mixer Group. " +
                 "The whole ramp is RELATIVE to it; otherwise SetFloat overwrites the inspector mix with 0 dB on the first frame.")]
        [SerializeField, Range(-40f, 0f)] private float _worldBusNeutralDb = 0f;
        [SerializeField, Range(-24f, 0f)] private float _worldDbAtFullDim = -4f;
        [SerializeField, Range(-40f, 0f)] private float _worldDbAtFullSevered = -9f;
        [SerializeField, Range(500f, 22000f)] private float _worldLowpassAtFullDim = 2600f;
        [SerializeField, Range(200f, 22000f)] private float _worldLowpassAtFullSevered = 1100f;

        [Header("Train Ambient Targets")]
        [Tooltip("Authored train ambient group baseline (dB) from the Audio Mixer Group. Same reasoning as " +
                 "_worldBusNeutralDb: without it the inspector mix is overwritten with 0 dB on the first frame and on Unbind.")]
        [SerializeField, Range(-40f, 0f)] private float _trainAmbientNeutralDb = 0f;
        [Tooltip("Highpass at full ChillT. ~250-350 Hz already removes the train's body.")]
        [SerializeField, Range(10f, 3000f)] private float _trainHighpassAtFullChill = 300f;
        [SerializeField, Range(10f, 3000f)] private float _trainHighpassAtFullDim = 700f;
        [SerializeField, Range(-40f, 0f)] private float _trainDbAtFullDim = -3f;
        [Tooltip("At full SeveredT the train must vanish from the mix entirely.")]
        [SerializeField, Range(-80f, 0f)] private float _trainDbAtFullSevered = -40f;

        [Header("Rail Compass")]
        [Tooltip("Virtual distance (m) at which the loop is placed toward the train; gives direction via " +
                 "regular 3D panning independent of real distance.")]
        [SerializeField, Min(1f)] private float _compassVirtualDistance = 9f;

        [SerializeField, Range(0f, 1f)] private float _compassMaxVolume = 0.5f;

        [Header("Rail Compass: Drift")]
        [Tooltip("Max direction error (degrees) at full SeveredT. The compass lies only a LITTLE: 20-25 degrees " +
                 "still lead to the train but remove confidence. Above 40 becomes disorientation, which is a defect.")]
        [SerializeField, Range(0f, 45f)] private float _compassDriftDegreesAtSevered = 22f;

        [Tooltip("Error wander frequency (Hz). Slow: direction should CREEP, not jitter. " +
                 "Above ~0.4 the player notices the source moving and reads it as an effect.")]
        [SerializeField, Range(0.02f, 1f)] private float _compassDriftFrequency = 0.13f;

        [Tooltip("Volume smoothing (1/sec) when entering/leaving the audible range.")]
        [SerializeField, Min(0.5f)] private float _compassVolumeSmoothing = 3f;

        [Header("Threshold Cues (SFXType, assign later)")]
        [Tooltip("Ear pop when moving OUT to a stricter tier. Identical at every threshold so the player " +
                 "learns the 'line' rather than collecting different sounds.")]
        [SerializeField] private SFXType _thresholdOutwardSfx = SFXType.None;

        [Tooltip("Reverse pop when returning. Must be more distinct than the outward one: the reprieve must read " +
                 "more clearly than the threat, or the player never learns escape is possible.")]
        [SerializeField] private SFXType _thresholdInwardSfx = SFXType.None;

        [Tooltip("Severed entry signature. ALWAYS the same clip with no variation: we are building a conditioned " +
                 "reflex, and reflexes do not form on a varying stimulus.")]
        [SerializeField] private SFXType _severanceSignatureSfx = SFXType.None;

        [SerializeField, Range(0f, 1f)] private float _thresholdVolume = 0.8f;

        [Tooltip("Signature volume, separate from threshold pops; it is an event of a different weight.")]
        [SerializeField, Range(0f, 1f)] private float _severanceVolume = 1f;

        [Tooltip("Seconds after the signature before it can play again. Guards against pacing along the boundary: " +
                 "5 m of hysteresis is not enough, and a signature heard twice stops being an event.")]
        [SerializeField, Min(0f)] private float _severanceRetriggerCooldown = 12f;

        [Header("Severance Silence Envelope")]
        [Tooltip("Delay before dropping into silence. Set to about the signature clip length: its attack must be " +
                 "heard before everything else vanishes, or cause and effect do not read.")]
        [SerializeField, Min(0f)] private float _silenceOnsetDelay = 0.5f;
        [SerializeField, Min(0.05f)] private float _silenceAttack = 0.2f;
        [Tooltip("How long to hold the hole, 2-4 s. Shorter does not read as an event; longer annoys.")]
        [SerializeField, Min(0.1f)] private float _silenceHold = 2.8f;
        [SerializeField, Min(0.1f)] private float _silenceRelease = 1.4f;
        [Tooltip("How deep the world bus drops (dB). Not -80: full zero reads as audio dropping out, not silence.")]
        [SerializeField, Range(-60f, -6f)] private float _silenceDepthDb = -32f;

        private enum SilencePhase { Idle, Delay, Attack, Hold, Release }

        private readonly Lazy<IAudioWriteService> _audio =
            new(() => ServiceLocator.Resolve<IAudioWriteService>());

        private bool _isBound;

        private SilencePhase _silencePhase = SilencePhase.Idle;
        private float _silenceTimer;
        private float _silenceDb;

        private float _nextSeveranceAllowedTime;
        private float _compassNoiseSeed;

        private float _lastWorldDb = float.NaN;
        private float _lastWorldLowpass = float.NaN;
        private float _lastTrainHighpass = float.NaN;
        private float _lastTrainDb = float.NaN;
        private float _outsideT; // 0 aboard .. 1 off the train, eased

        private const float NeutralCutoffHz = 22000f;
        private const float NeutralHighpassHz = 10f;

        private void OnDestroy() => Unbind();

        private void Update()
        {
            // IsLocalAuthority is set in OnNetworkSpawn (after Start), so binding is lazy.
            if (!_director.IsLocalAuthority)
            {
                Unbind();
                return;
            }

            if (!_isBound)
            {
                _isBound = true;
                _director.OnTierCrossed += HandleTierCrossed;
                EnsureCompassPlaying(); // Local only: four silent loops would be wasted.
                ApplyNeutralMixer();
            }

            TickSilenceEnvelope();
            // A ghost feels no cold: the warmth layers go neutral and the world sits under a light low-pass instead.
            // Watching a living contributor, the ghost hears the world plainly, as they do (their cold stays theirs).
            if (PlayerGhost.LocalIsSpectating) ApplyMixerTargets(0f, 0f, 0f);
            else if (PlayerGhost.LocalIsGhost) ApplyMixerTargets(0f, 0f, 0f, _ghostWorldLowpassHz);
            else ApplyMixerTargets(_director.ChillT, _director.DimT, _director.SeveredT, WeatherLowpassHz());
            TickRailCompass();
        }

        /// <summary>Leg condition low-pass (whiteout) on the world bus, only off the train: inside it sounds as usual.
        /// The world bus carries TrainAmbient too, so the engine is muffled outside like every other world sound.</summary>
        private float WeatherLowpassHz()
        {
            _outsideT = Mathf.MoveTowards(_outsideT, _director.IsAboard ? 0f : 1f, Time.deltaTime / _weatherFadeSeconds);
            float hz = AcousticWeather.LowPassHz;
            if (hz <= 0f || hz >= NeutralCutoffHz || _outsideT <= 0f) return NeutralCutoffHz;
            return NeutralCutoffHz * Mathf.Pow(hz / NeutralCutoffHz, _outsideT); // log sweep: even to the ear
        }

        /// <summary>Idempotent rollback. Exposed mixer parameters are process-global state and do NOT
        /// reset on their own when this object is destroyed.</summary>
        private void Unbind()
        {
            if (!_isBound) return;
            _isBound = false;

            _director.OnTierCrossed -= HandleTierCrossed;
            ApplyNeutralMixer();

            if (_railCompassSource != null)
            {
                _railCompassSource.volume = 0f;
                _railCompassSource.Stop();
            }
        }

        private void ApplyMixerTargets(float chillT, float dimT, float severedT, float lowpassCapHz = NeutralCutoffHz)
        {
            // dB targets are OFFSETS from the authored baseline so SetFloat never overwrites the mixer group's own value.
            float worldDb = _worldBusNeutralDb + _worldDbAtFullDim * dimT + _worldDbAtFullSevered * severedT + _silenceDb;
            float worldLowpass = Mathf.Lerp(
                Mathf.Lerp(NeutralCutoffHz, _worldLowpassAtFullDim, dimT), _worldLowpassAtFullSevered, severedT);

            float trainHighpass = Mathf.Lerp(
                Mathf.Lerp(NeutralHighpassHz, _trainHighpassAtFullChill, chillT), _trainHighpassAtFullDim, dimT);
            float trainDb = _trainAmbientNeutralDb + _trainDbAtFullDim * dimT + _trainDbAtFullSevered * severedT;

            WriteDb(_worldBusVolumeParameter, worldDb, ref _lastWorldDb);
            WriteRaw(_worldBusLowpassParameter, Mathf.Min(worldLowpass, lowpassCapHz), ref _lastWorldLowpass);
            WriteRaw(_trainAmbientHighpassParameter, trainHighpass, ref _lastTrainHighpass);
            WriteDb(_trainAmbientVolumeParameter, trainDb, ref _lastTrainDb);
        }

        private void ApplyNeutralMixer()
        {
            _silenceDb = 0f;
            _silencePhase = SilencePhase.Idle;

            WriteDb(_worldBusVolumeParameter, _worldBusNeutralDb, ref _lastWorldDb);
            WriteRaw(_worldBusLowpassParameter, NeutralCutoffHz, ref _lastWorldLowpass);
            WriteRaw(_trainAmbientHighpassParameter, NeutralHighpassHz, ref _lastTrainHighpass);
            WriteDb(_trainAmbientVolumeParameter, _trainAmbientNeutralDb, ref _lastTrainDb);
        }

        // Write only on noticeable change; no need to poke the mixer every frame.
        private void WriteDb(MixerParameter parameter, float db, ref float last)
        {
            if (!float.IsNaN(last) && Mathf.Abs(last - db) < 0.05f) return;
            last = db;
            _audio.Value.SetMixerVolumeDB(parameter, db);
        }

        private void WriteRaw(MixerParameter parameter, float value, ref float last)
        {
            if (!float.IsNaN(last) && Mathf.Abs(last - value) < 1f) return;
            last = value;
            _audio.Value.SetMixerRawValue(parameter, value);
        }

        /// <summary>
        /// Compass volume depends ONLY on whether it is audible at all, with no modulation: an envelope dip
        /// would cut the loop at a random point and read as a glitchy fader.
        ///
        /// Unreliability lives in DIRECTION instead: the player has no reference for "correct", so a source
        /// drifting a few degrees cannot be identified as an error, while 20 degrees still lead to the train.
        /// </summary>
        private void TickRailCompass()
        {
            if (_railCompassSource == null) return;

            float severedT = _director.SeveredT;
            Vector3 direction = ResolveCompassDirection(severedT);
            _railCompassSource.transform.position = transform.position + direction * _compassVirtualDistance;

            float target = PlayerGhost.LocalIsGhost ? 0f : _compassMaxVolume * Mathf.Max(_director.DimT, severedT);
            _railCompassSource.volume = Mathf.Lerp(
                _railCompassSource.volume, target, 1f - Mathf.Exp(-_compassVolumeSmoothing * Time.deltaTime));
        }

        private Vector3 ResolveCompassDirection(float severedT)
        {
            Vector3 toTrain = _director.NearestTrainPoint - transform.position;
            Vector3 direction = toTrain.sqrMagnitude > 0.01f ? toTrain.normalized : transform.forward;

            if (severedT <= 0.001f || _compassDriftDegreesAtSevered <= 0f) return direction;

            // Perlin, not Random: the error must CREEP; a frame-to-frame jump would sound like a source switch.
            float noise = Mathf.PerlinNoise(_compassNoiseSeed, Time.time * _compassDriftFrequency);
            float degrees = (noise * 2f - 1f) * _compassDriftDegreesAtSevered * severedT;

            return Quaternion.AngleAxis(degrees, Vector3.up) * direction;
        }

        private void EnsureCompassPlaying()
        {
            if (_railCompassSource == null) return;

            _compassNoiseSeed = UnityEngine.Random.Range(0f, 1000f);
            _railCompassSource.loop = true;
            _railCompassSource.volume = 0f;
            if (!_railCompassSource.isPlaying) _railCompassSource.Play();
        }

        private void HandleTierCrossed(int previousTier, int newTier)
        {
            if (PlayerGhost.LocalIsGhost) return; // the cold has no hold on a ghost: no pops, no silence
            int severedTier = _director.SeveredTierIndex;

            // Only the CROSSING counts, not being past the threshold.
            bool enteredSeverance = previousTier < severedTier && newTier >= severedTier;

            if (enteredSeverance && TryConsumeSeveranceCooldown())
            {
            // The signature plays INSTEAD of the regular pop; a second sound on the same frame would mask it.
                PlayCue(_severanceSignatureSfx, _severanceVolume);
                StartSilenceEnvelope();
                return;
            }

            PlayCue(newTier > previousTier ? _thresholdOutwardSfx : _thresholdInwardSfx, _thresholdVolume);
        }

        private bool TryConsumeSeveranceCooldown()
        {
            if (Time.time < _nextSeveranceAllowedTime) return false;
            _nextSeveranceAllowedTime = Time.time + _severanceRetriggerCooldown;
            return true;
        }

        /// <summary>
        /// SFXBus.Body is the bare body bus that deliberately survives world attenuation. The World bus sits
        /// under WorldBus, i.e. under the very ducking and lowpass this class drives, and an ear pop is not a world sound anyway.
        /// </summary>
        private void PlayCue(SFXType type, float volume)
        {
            if (type == SFXType.None) return;
            _audio.Value.PlaySFX(type, SFXBus.Body, transform.position, volume, SFXRolloff.TwoD);
        }

        private void StartSilenceEnvelope()
        {
            _silencePhase = SilencePhase.Delay;
            _silenceTimer = _silenceOnsetDelay;
        }

        private void TickSilenceEnvelope()
        {
            if (_silencePhase == SilencePhase.Idle) return;

            _silenceTimer -= Time.deltaTime;

            switch (_silencePhase)
            {
                case SilencePhase.Delay:
                    if (_silenceTimer <= 0f) AdvanceSilence(SilencePhase.Attack, _silenceAttack);
                    break;
                case SilencePhase.Attack:
                    _silenceDb = Mathf.Lerp(_silenceDepthDb, 0f, Mathf.Clamp01(_silenceTimer / _silenceAttack));
                    if (_silenceTimer <= 0f) AdvanceSilence(SilencePhase.Hold, _silenceHold);
                    break;
                case SilencePhase.Hold:
                    _silenceDb = _silenceDepthDb;
                    if (_silenceTimer <= 0f) AdvanceSilence(SilencePhase.Release, _silenceRelease);
                    break;
                case SilencePhase.Release:
                    _silenceDb = Mathf.Lerp(0f, _silenceDepthDb, Mathf.Clamp01(_silenceTimer / _silenceRelease));
                    if (_silenceTimer <= 0f) AdvanceSilence(SilencePhase.Idle, 0f);
                    break;
            }
        }

        private void AdvanceSilence(SilencePhase next, float duration)
        {
            _silencePhase = next;
            _silenceTimer = duration;
            if (next == SilencePhase.Idle) _silenceDb = 0f;
        }

#if UNITY_EDITOR

        /// <summary>
        /// Shows how much the compass lies: green is the truth, red is what the player hears.
        /// Tuning _compassDriftDegreesAtSevered by ear alone is not practical.
        /// </summary>
        private void OnDrawGizmosSelected()
        {
            if (!Application.isPlaying || _director == null || !_director.IsLocalAuthority) return;

            Vector3 origin = transform.position;
            Vector3 truePoint = _director.NearestTrainPoint;

            Gizmos.color = Color.green;
            Gizmos.DrawLine(origin, origin + (truePoint - origin).normalized * _compassVirtualDistance);

            if (_railCompassSource != null)
            {
                Gizmos.color = Color.Lerp(Color.yellow, Color.red, _director.SeveredT);
                Gizmos.DrawLine(origin, _railCompassSource.transform.position);
                Gizmos.DrawWireSphere(_railCompassSource.transform.position, 0.4f);
            }

            var style = new UnityEngine.GUIStyle(UnityEditor.EditorStyles.boldLabel)
            { normal = { textColor = Color.white } };

            UnityEditor.Handles.Label(origin + Vector3.up * 1.4f,
                $"compass vol {(_railCompassSource != null ? _railCompassSource.volume : 0f):0.00}\n" +
                $"silence {_silencePhase} {_silenceDb:0.0} dB", style);
        }

#endif
    }
}