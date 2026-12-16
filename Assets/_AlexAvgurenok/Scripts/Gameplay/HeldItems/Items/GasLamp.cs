using Avgurenok.API;
using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using DG.Tweening;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Gas lamp. Inherits tracking behavior from HeldItemBase.
    ///
    /// Unlike Flashlight, both ON and OFF are gradual: turning on flickers up into a
    /// steady flame with a constant low-amplitude flame jitter; turning off is a fade
    /// (flame starving for gas) with a few dying flickers inside the fade, not a snap.
    ///
    /// Sync: _isOn — NetworkVariable (server-written via RPC), same authority pattern
    /// as Flashlight. The valve click is a synced one-shot (HeldItemBase._audio.PlayUse).
    /// The flame's own burn/fade loop is a local, unsynced AudioSource — a few frames of
    /// drift between clients is invisible and matches the "corrupted program" tone.
    ///
    /// Anti-blind self-dimming: purely local, not synced at all. OnEquip/OnUnequip already
    /// only fire on the machine that owns the item (HeldItemSlots is per-player, pure C#,
    /// never touched for anyone else's items), so this needs no IsOwner check of its own —
    /// it just eases the flame Light's Volumetrics→Multiplier down while held and back up
    /// once dropped, so the carrier isn't staring into their own fog halo.
    /// </summary>
    public class GasLamp : HeldItemBase, IEmissiveLightSource
    {
        [Header("Light")]
        [Tooltip("This Light's Inspector Intensity is 100% (base lamp output, e.g. 1650 lumens). The class never writes an absolute value, only a 0..1 multiplier on top of it.")]
        [SerializeField] private Light _flameLight;

        [Header("Anti-blind volumetrics (local only)")]
        [Tooltip("Volumetrics multiplier on _flameLight while the LOCAL player carries it (hand or pocket). Affects only the carrier's own camera fog, not how others see it.")]
        [SerializeField, Range(0f, 1f)] private float _volumetricMultiplierWhenCarried = 0.15f;

        [Header("Flicker on enable")]
        [Tooltip("Pause between the toggle RPC and the first glimmer of light; sync it with the click/ignition in the sound.")]
        [SerializeField] private float _ignitionDelay = 0f;
        [SerializeField] private int _flickerCount = 4;
        [SerializeField] private float _flickerMinDuration = 0.05f;
        [SerializeField] private float _flickerMaxDuration = 0.14f;
        [Tooltip("Brightness during the dark flicker phase, as a fraction of 100% (0.15 = dim smolder; an open flame never fully dies between flashes).")]
        [SerializeField, Range(0f, 0.6f)] private float _flickerLowFactor = 0.15f;

        [Header("Flame jitter (steady burn)")]
        [Tooltip("Constant small brightness jitter as a fraction of 100% (0.06 = ±6%) while lit, to mimic a live flame.")]
        [SerializeField, Range(0f, 0.3f)] private float _jitterAmplitude = 0.06f;
        [SerializeField] private float _jitterSpeed = 14f;

        [Header("Fade out (gas starving)")]
        [Tooltip("Total fade-out duration when turned off.")]
        [SerializeField] private float _fadeOutDuration = 1.1f;
        [Tooltip("How many times the flame sputters during the fade before going out.")]
        [SerializeField] private int _dyingFlickerCount = 3;

        [Header("Flame audio")]
        [Tooltip("Looping flame hum/crackle. Bypasses the shared ItemAudio pool because it needs a controlled fade, not a one-shot.")]
        [SerializeField] private AudioSource _flameAudioSource;
        [SerializeField, Range(0f, 1f)] private float _flameAudioVolume = 0.5f;

        [SerializeField] private bool _isOnByDefault = true;

        private readonly NetworkVariable<bool> _isOn = new(
            value: true,
            readPerm: NetworkVariableReadPermission.Everyone,
            writePerm: NetworkVariableWritePermission.Server
        );

        /// <summary>0 = fully off, 1 = full/idle brightness — see IEmissiveLightSource. Always
        /// kept in lockstep with _flameLight.intensity via SetFlameIntensity, the single write
        /// path every flicker/fade routine below goes through.</summary>
        public float CurrentBrightnessFactor { get; private set; } = 1f;

        private CancellationTokenSource _lightRoutineCts;
        private float _jitterSeed;

        /// <summary>The prefab's own Light.intensity, read once, treated as 100%. Never overwritten with a literal — only ever multiplied.</summary>
        private float _baseIntensity;

        /// <summary>Set after the first authored-baseline capture; see CaptureAuthoredBaselinesOnce.</summary>
        private bool _baselinesCaptured;

        // ⚠️ URP: anti-blind volumetric dimming disabled for now — was driven by HDRP's
        // HDAdditionalLightData.volumetricDimmer (same as Flashlight). TweenVolumetricMultiplier/
        // KillVolumetricTween below are now no-ops until a URP-side equivalent lands.
        private float _baseVolumetricMultiplier;
        private Tweener _volumetricTween;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            CaptureAuthoredBaselinesOnce();
            _jitterSeed = UnityEngine.Random.Range(0f, 100f);
            _isOn.OnValueChanged += OnLightStateChanged;
            ApplyImmediateState(_isOn.Value);
            if (IsServer)
            {
                _isOn.Value = _isOnByDefault;
            }
        }

        /// <summary>
        /// Captures the authored "100%" exactly once per object lifetime; the flag IS the fix.
        /// OnNetworkSpawn repeats on clients for world items (WorldItemInterestService show/hide), and by then
        /// intensity is written every frame by jitter, or is zero when off. Re-reading it made _baseIntensity drift
        /// down or hit zero, leaving the lamp permanently dark; the host never respawns so it never saw this.
        /// Same for _baseVolumetricMultiplier, which the anti-blind tween dims while carried.
        /// </summary>
        private void CaptureAuthoredBaselinesOnce()
        {
            if (_baselinesCaptured) return;
            _baselinesCaptured = true;

            if (_flameLight == null) return;

            _baseIntensity = _flameLight.intensity;

            if (_baseIntensity <= 0f)
            {
                Debug.LogWarning(
                    $"[GasLamp] {name}: prefab _flameLight.intensity is zero, so there is no brightness " +
                    "to scale from and the lamp will stay dark. Set a non-zero Intensity.", this);
            }
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _isOn.OnValueChanged -= OnLightStateChanged;
            StopLightRoutine();
            KillVolumetricTween();
        }

        /// <summary>
        /// Marked from afar: a tool in a dark car is even harder to find than coal in a field,
        /// since it lies among unmarked trash.
        /// </summary>
        protected override bool IsWorldMarkable => true;

        protected override void OnEquip()
        {
            ApplyImmediateState(_isOn.Value);
            TweenVolumetricMultiplier(_volumetricMultiplierWhenCarried);
        }

        protected override void OnUnequip()
        {
            // 🐛 Hard-snap, not just StopLightRoutine(): if the toggle flicker/fade routine
            // gets cut mid-flight by a drop, it leaves _flameLight at whatever intensity it
            // happened to be at that frame — and since OnLightStateChanged already fired
            // before the drop, nothing else will ever re-apply the real _isOn state to a
            // dropped-in-world lamp. ApplyImmediateState both stops the routine AND forces
            // the visuals/audio to match _isOn.Value, so the lamp on the ground always reads
            // as fully on or fully off, never stuck mid-flicker/mid-fade.
            ApplyImmediateState(_isOn.Value);
            TweenVolumetricMultiplier(_baseVolumetricMultiplier);
        }

        protected override string UseHint => "LMB  ON / OFF";

        protected override void OnUseInternal()
        {
            if (!IsOwner) return;
            ToggleRpc();
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void ToggleRpc()
        {
            _isOn.Value = !_isOn.Value;
        }

        private void OnLightStateChanged(bool previous, bool current)
        {
            if (current) TurnOnRoutine().Forget();
            else TurnOffRoutine().Forget();
        }

        /// <summary>
        /// Hard snap used on spawn/equip — no flicker-up replay for a state we're just
        /// catching up to, but jitter must still run: a lamp that's already lit on the
        /// scene (or one you just picked up already on) is just as alive as one you
        /// just switched on by hand.
        /// </summary>
        private void ApplyImmediateState(bool state)
        {
            StopLightRoutine();
            if (_flameLight == null)
            {
                SetFlameAudio(state);
                return;
            }

            _flameLight.enabled = state;
            SetFlameIntensity(state ? _baseIntensity : 0f);
            SetFlameAudio(state);

            if (state)
            {
                _lightRoutineCts = new CancellationTokenSource();
                SteadyJitterLoop(_lightRoutineCts.Token).Forget();
            }
        }

        private async UniTaskVoid TurnOnRoutine()
        {
            StopLightRoutine();
            _lightRoutineCts = new CancellationTokenSource();
            var token = _lightRoutineCts.Token;

            if (_flameLight == null) return;

            if (_ignitionDelay > 0f)
            {
                _flameLight.enabled = false;
                await Delay(_ignitionDelay, token);
                if (token.IsCancellationRequested) return;
            }

            _flameLight.enabled = true;
            SetFlameAudio(true);

            for (int i = 0; i < _flickerCount; i++)
            {
                SetFlameIntensity(_baseIntensity * _flickerLowFactor);
                await Delay(UnityEngine.Random.Range(_flickerMinDuration, _flickerMaxDuration), token);
                if (token.IsCancellationRequested) return;

                SetFlameIntensity(_baseIntensity);
                await Delay(UnityEngine.Random.Range(_flickerMinDuration, _flickerMaxDuration), token);
                if (token.IsCancellationRequested) return;
            }

            SetFlameIntensity(_baseIntensity);
            await SteadyJitterLoop(token);
        }

        /// <summary>Runs until cancelled by a turn-off or despawn — small sine-ish wobble, not random noise, so it reads as a flame and not static.</summary>
        private async UniTask SteadyJitterLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                float wobble = Mathf.PerlinNoise(_jitterSeed, Time.time * _jitterSpeed) - 0.5f;
                float factor = 1f + wobble * 2f * _jitterAmplitude;
                SetFlameIntensity(_baseIntensity * factor);
                await UniTask.Yield(PlayerLoopTiming.Update, token).SuppressCancellationThrow();
            }
        }

        private async UniTaskVoid TurnOffRoutine()
        {
            StopLightRoutine();
            _lightRoutineCts = new CancellationTokenSource();
            var token = _lightRoutineCts.Token;

            if (_flameLight == null)
            {
                SetFlameAudio(false);
                return;
            }

            float startIntensity = _flameLight.intensity;
            float startVolume = _flameAudioSource != null ? _flameAudioSource.volume : 0f;
            float elapsed = 0f;

            // Fixed dying-flicker checkpoints spread across the fade, decreasing ceiling each time.
            float nextFlickerAt = _fadeOutDuration / (_dyingFlickerCount + 1);
            int flickersLeft = _dyingFlickerCount;

            while (elapsed < _fadeOutDuration)
            {
                elapsed += Time.deltaTime;
                if (token.IsCancellationRequested) return;

                float t = Mathf.Clamp01(elapsed / _fadeOutDuration);
                float baseFade = Mathf.Lerp(startIntensity, 0f, t);

                if (flickersLeft > 0 && elapsed >= nextFlickerAt)
                {
                    flickersLeft--;
                    nextFlickerAt += _fadeOutDuration / (_dyingFlickerCount + 1);
                    await DyingFlicker(baseFade, token);
                    if (token.IsCancellationRequested) return;
                }

                SetFlameIntensity(baseFade);
                if (_flameAudioSource != null)
                    _flameAudioSource.volume = Mathf.Lerp(startVolume, 0f, t);

                await UniTask.Yield(PlayerLoopTiming.Update, token).SuppressCancellationThrow();
            }

            SetFlameIntensity(0f);
            _flameLight.enabled = false;
            SetFlameAudio(false);
        }

        /// <summary>One quick drop-and-recover within the fade — pretends the flame catches itself before finally dying.</summary>
        private async UniTask DyingFlicker(float floorIntensity, CancellationToken token)
        {
            SetFlameIntensity(floorIntensity * _flickerLowFactor);
            await Delay(_flickerMinDuration, token);
            if (token.IsCancellationRequested) return;
            SetFlameIntensity(floorIntensity);
        }

        private void SetFlameAudio(bool state)
        {
            if (_flameAudioSource == null) return;

            if (state)
            {
                _flameAudioSource.volume = _flameAudioVolume;
                if (!_flameAudioSource.isPlaying) _flameAudioSource.Play();
            }
            else
            {
                _flameAudioSource.Stop();
            }
        }

        /// <summary>
        /// Eases _flameLightHD.volumetricDimmer to the target — carried value on Equip,
        /// original _baseVolumetricMultiplier on Unequip. Purely visual, never networked:
        /// each client runs this only for items it locally equips/drops (see class doc).
        /// </summary>
        private void TweenVolumetricMultiplier(float target)
        {
            // URP: no-op until a URP-side volumetric dimmer handle exists (see field comment above).
        }

        private void KillVolumetricTween()
        {
            if (_volumetricTween != null && _volumetricTween.IsActive())
                _volumetricTween.Kill();
            _volumetricTween = null;
        }

        /// <summary>Single write path for _flameLight.intensity — every flicker/fade routine
        /// above goes through this instead of assigning intensity directly, so
        /// CurrentBrightnessFactor (IEmissiveLightSource) can never drift out of sync with what's
        /// actually applied to the Light.</summary>
        private void SetFlameIntensity(float intensity)
        {
            if (_flameLight == null) return;
            _flameLight.intensity = intensity;

            // Clamp at zero: VoidLightMaterialSync treats strict "> 0" as lit and disables the glass renderers at zero.
            CurrentBrightnessFactor = _baseIntensity > 0f
                ? Mathf.Max(0f, intensity / _baseIntensity)
                : 0f;
        }

        private static async UniTask Delay(float seconds, CancellationToken token)
        {
            await UniTask.Delay(TimeSpan.FromSeconds(seconds), cancellationToken: token).SuppressCancellationThrow();
        }

        private void StopLightRoutine()
        {
            _lightRoutineCts?.Cancel();
            _lightRoutineCts?.Dispose();
            _lightRoutineCts = null;
        }
    }
}