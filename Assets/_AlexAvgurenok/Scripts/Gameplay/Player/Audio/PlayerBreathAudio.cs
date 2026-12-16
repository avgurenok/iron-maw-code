using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Who is currently asking the body to breathe harder. Append only — never reorder. 🫁</summary>
    public enum BreathDemandChannel
    {
        Warmth = 0,   // retired: distance from the train no longer drives breath
        Stamina = 1,  // missing stamina: light breath that deepens into heavy, peak while Exhausted
        Injury = 2,   // reserved: blood loss
        Fear = 3,     // reserved: monster proximity
        Stun = 4,     // timed pulse: knife, hunter, owl survived by hat
        Void = 5,     // Persecutor gravity: pull, surrender, final pull into the Void
    }

    /// <summary>
    /// ONE breath for the whole player. Every demand goes through here and the LOUDEST one wins;
    /// the body has one voice, only the reason changes. Stamina, stun and void share this mix, so they never stack.
    ///
    /// Self-driven channels (polled here, owner only): Stamina and Void. Event channels (Stun) come in through
    /// <see cref="Pulse"/>, called by the stun RPC handlers on the victim.
    ///
    /// Vertical mixing only: both loops play from spawn at zero volume and are cross-faded.
    /// Never Play/Stop on state change — that clicks and drifts the loops out of phase.
    /// Route these sources to a mixer group that is NOT under the world attenuation bus.
    ///
    /// Personal feedback, owner-only. Plain MonoBehaviour (lives on CameraRoot), so ownership can't be trusted in
    /// Awake/Start — NGO sets it in OnNetworkSpawn, after Start. Re-checked every Update().
    /// </summary>
    public class PlayerBreathAudio : MonoBehaviour
    {
        [Header("Loops")]
        [Tooltip("Calm breathing. Audible at low demand, fades out as the strained loop comes in.")]
        [SerializeField, RequiredValue] private AudioSource _calmLoop;

        [Tooltip("Strained/ragged breathing. Takes over the mix entirely at high demand.")]
        [SerializeField, RequiredValue] private AudioSource _strainedLoop;

        [Header("Levels")]
        [SerializeField, Range(0f, 1f)] private float _calmMaxVolume = 0.35f;
        [SerializeField, Range(0f, 1f)] private float _strainedMaxVolume = 0.6f;

        [Header("Crossfade Shape")]
        [Tooltip("Demand at which calm breathing reaches full volume.")]
        [SerializeField, Range(0.05f, 1f)] private float _calmFullAt = 0.35f;

        [Tooltip("Demand at which calm starts handing over to strained.")]
        [SerializeField, Range(0.05f, 1f)] private float _handoverStart = 0.45f;

        [Tooltip("Demand at which only strained remains in the mix.")]
        [SerializeField, Range(0.1f, 1f)] private float _handoverEnd = 0.9f;

        [Header("Pitch")]
        [Tooltip("Pitch at zero demand. Below 1 = slower, rested breathing.")]
        [SerializeField, Range(0.8f, 1f)] private float _pitchAtRest = 0.92f;

        [Tooltip("Pitch at maximum demand. Above 1 = faster and more anxious. Keep it subtle: " +
                 "above ~1.15 reads as a sped-up recording, not fear.")]
        [SerializeField, Range(0.8f, 1.4f)] private float _pitchAtFullDemand = 1.12f;

        [Header("Smoothing")]
        [Tooltip("Rate of approach when demand falls (1/s).")]
        [SerializeField, Min(0.5f)] private float _demandSmoothing = 2.5f;

        [Tooltip("Rate of approach when demand rises (1/s). Faster, so a short stun still gets its breath.")]
        [SerializeField, Min(0.5f)] private float _attackSmoothing = 7f;

        [Header("Event Demand")]
        [Tooltip("Longest heavy-breath pulse (s) a stun can ask for.")]
        [SerializeField, Min(0.5f)] private float _maxPulseSeconds = 6f;

        [Tooltip("Void gravity: demand at the first touch of pull; rises to 1 at full pull. Above the handover " +
                 "start so the pull always reads as heavy breath, never calm.")]
        [SerializeField, Range(0.5f, 1f)] private float _voidDemandFloor = 0.75f;

        /// <summary>Smoothed final demand 0..1, for debugging and future consumers (camera shake, VHS).</summary>
        public float CurrentIntensity { get; private set; }

        private const int ChannelCount = 6;

        private readonly float[] _demands = new float[ChannelCount];
        private float _stunUntil;
        private NetworkObject _networkObject;
        private PlayerComponentsContainer _player;

        private void Awake()
        {
            _networkObject = GetComponentInParent<NetworkObject>();
            _player = PlayerComponentsContainer.Of(this);
        }

        private void Start()
        {
            EnsurePlaying(_calmLoop);
            EnsurePlaying(_strainedLoop);
        }

        /// <summary>Sets demand from one source. The result is the max across channels, not the sum.</summary>
        public void SetDemand(BreathDemandChannel channel, float intensity01)
        {
            int index = (int)channel;
            if (index < 0 || index >= _demands.Length) return;
            _demands[index] = Mathf.Clamp01(intensity01);
        }

        /// <summary>Heavy breath for <paramref name="seconds"/> (stun). Owner only; longer pulses win over shorter.</summary>
        public void PulseStun(float seconds)
        {
            if (_networkObject != null && !_networkObject.IsOwner) return;
            float until = Time.unscaledTime + Mathf.Clamp(seconds, 0f, _maxPulseSeconds);
            _stunUntil = Mathf.Max(_stunUntil, until);
        }

        private void Update()
        {
            // Remote copies on this client must not drive the mix; see the ownership gate above.
            if (_networkObject != null && !_networkObject.IsOwner) return;

            PollSelfDrivenChannels();

            float target = 0f;
            for (int i = 0; i < _demands.Length; i++) target = Mathf.Max(target, _demands[i]);

            float rate = target > CurrentIntensity ? _attackSmoothing : _demandSmoothing;
            CurrentIntensity = Mathf.Lerp(CurrentIntensity, target, 1f - Mathf.Exp(-rate * Time.deltaTime));
            ApplyMix(CurrentIntensity);
        }

        private void PollSelfDrivenChannels()
        {
            bool dead = _player != null && _player.Health != null && _player.Health.IsDead;
            if (_player == null || dead)
            {
                for (int i = 0; i < _demands.Length; i++) _demands[i] = 0f;
                return;
            }

            // Less stamina = more breath: light and slow when barely tired, heavy near empty, peak while Exhausted.
            PlayerStamina stamina = _player.Stamina;
            float staminaDemand = 0f;
            if (stamina != null) staminaDemand = stamina.IsExhausted ? 1f : 1f - Mathf.Clamp01(stamina.Normalized);
            SetDemand(BreathDemandChannel.Stamina, staminaDemand);

            SetDemand(BreathDemandChannel.Stun, Time.unscaledTime < _stunUntil ? 1f : 0f);

            // Pull, surrender and the final drag through objects all read as full body claim.
            VoidExposureState voidState = _player.VoidExposure;
            float pull = 0f;
            if (voidState != null) pull = voidState.IsBodyClaimed ? 1f : voidState.PullIntensity;
            SetDemand(BreathDemandChannel.Void, pull > 0.001f ? Mathf.Lerp(_voidDemandFloor, 1f, pull) : 0f);
        }

        private void ApplyMix(float intensity)
        {
            float strainedWeight = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(_handoverStart, _handoverEnd, intensity));
            float calmWeight = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, _calmFullAt, intensity)) * (1f - strainedWeight);
            float pitch = Mathf.Lerp(_pitchAtRest, _pitchAtFullDemand, intensity);

            if (_calmLoop != null)
            {
                _calmLoop.volume = _calmMaxVolume * calmWeight;
                _calmLoop.pitch = pitch;
            }

            if (_strainedLoop != null)
            {
                _strainedLoop.volume = _strainedMaxVolume * strainedWeight;
                _strainedLoop.pitch = pitch;
            }
        }

        private static void EnsurePlaying(AudioSource source)
        {
            if (source == null) return;
            source.loop = true;
            source.volume = 0f;
            if (!source.isPlaying) source.Play();
        }
    }
}
