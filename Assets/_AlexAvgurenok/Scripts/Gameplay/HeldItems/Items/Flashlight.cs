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
    /// Handheld flashlight. Inherits tracking behavior from HeldItemBase.
    ///
    /// Rebuilt on GasLamp's async/CancellationToken skeleton (same NetworkVariable +
    /// RPC-toggle authority pattern) — but the FEEL is the opposite of the gas lamp:
    /// an old, mechanical hand flashlight, not a living flame.
    ///   - ON: a burst of flicker (loose bulb/spring contact catching) before the beam
    ///     settles steady. No continuous jitter afterward — a flashlight beam doesn't breathe.
    ///   - OFF: an instant snap, no fade, no flicker — a spring switch just lets go and the
    ///     bulb stops.
    ///   - Both directions wait _clickToggleDelay before the light actually reacts: the
    ///     button's use-sound is a double click, and this delay is tuned to land the light
    ///     change on the SECOND hit of that clip, not the first.
    ///
    /// Sync: _isOn — NetworkVariable (server-written via RPC), same authority pattern as
    /// GasLamp. The click sound itself is a synced one-shot (HeldItemBase._audio.PlayUse).
    /// The flicker-up is a local, unsynced visual — a few frames of drift between clients
    /// is invisible and, per the original design intent, even enhances the horror atmosphere.
    ///
    /// Anti-blind self-dimming: purely local, not synced at all — same mechanism as GasLamp.
    /// OnEquip/OnUnequip already only fire on the machine that owns the item (HeldItemSlots
    /// is per-player, pure C#, never touched for anyone else's items), so this needs no
    /// IsOwner check of its own — it fades the Volumetric Fog Light out while carried and back in once dropped.
    /// </summary>
    public class Flashlight : HeldItemBase, IEmissiveLightSource
    {
        [Header("Light")]
        [SerializeField] private Light _spotLight;

        [Header("Fog cost saving (local only)")]
        [Tooltip("Seconds to fade the fog glow out (and back in on drop) for the local carrier.")]
        [SerializeField, Min(0f)] private float _volumetricFadeSeconds = 0.6f;

        [Header("Click sync")]
        [Tooltip("Delay between the toggle RPC and the light actually switching. The click sound is double: match the SECOND click in the clip, for both on and off.")]
        [SerializeField] private float _clickToggleDelay = 0.12f;

        [Header("Flicker on power-up (ON only)")]
        [Tooltip("Flickers before the beam settles, like a loose bulb contact. Turning off never flickers, it just snaps off.")]
        [SerializeField] private int _flickerCount = 4;
        [SerializeField] private float _flickerMinDuration = 0.02f;
        [SerializeField] private float _flickerMaxDuration = 0.08f;
        [Tooltip("Pause after the last flicker before the beam stays on.")]
        [SerializeField] private float _flickerSettleDelay = 0.05f;

        [SerializeField] private bool _isOnByDefault = true;

        private readonly NetworkVariable<bool> _isOn = new(
            value: true,
            readPerm: NetworkVariableReadPermission.Everyone,
            writePerm: NetworkVariableWritePermission.Server
        );

        /// <summary>0 or 1 — see IEmissiveLightSource. Flashlight has no continuous jitter, so
        /// this is always exactly the Light's enabled bit, never an intermediate value; kept in
        /// lockstep via SetSpotLightEnabled, the single write path every routine below goes
        /// through.</summary>
        public float CurrentBrightnessFactor { get; private set; } = 1f;

        /// <summary>The beam. Read by the render cheat (render.bright) to copy its look onto a camera-rigid test lamp.</summary>
        public Light SpotLight => _spotLight;

        private CancellationTokenSource _lightRoutineCts;

        private const float FarClipCheckSeconds = 0.5f;
        private const float FarClipMargin = 5f;
        private float _farClipTimer;
        private bool _beyondFarClip;
        /// <summary>The state the toggle logic wants, before the far-clip cull is applied.</summary>
        private bool _wantsLight;

        private FogLightResponse _fogLight;
        private float _baseFogIntensity = 1f;
        private Tweener _volumetricTween;

        /// <summary>Set after the first authored-baseline capture; see CaptureAuthoredBaselinesOnce.</summary>
        private bool _baselinesCaptured;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            CaptureAuthoredBaselinesOnce();
            _isOn.OnValueChanged += OnLightStateChanged;
            ApplyImmediateState(_isOn.Value);
            if (IsServer)
            {
                _isOn.Value = _isOnByDefault;
            }
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _isOn.OnValueChanged -= OnLightStateChanged;
            StopLightRoutine();
            KillVolumetricTween();
            if (_fogLight != null)
            {
                _fogLight.FogIntensity = _baseFogIntensity;
                _fogLight.Volumetric = true;
            }
        }

        /// <summary>
        /// Captures authored values exactly once per object lifetime. OnNetworkSpawn repeats for world items
        /// (WorldItemInterestService show/hide), and by then the anti-blind tween has dimmed the volumetrics;
        /// re-reading would lock in the carried value forever. Same bug as GasLamp.CaptureAuthoredBaselinesOnce.
        /// </summary>
        private void CaptureAuthoredBaselinesOnce()
        {
            if (_baselinesCaptured) return;
            _baselinesCaptured = true;
            CarriedGearShadows.ExcludeFromShadows(_spotLight);
            _fogLight = _spotLight != null ? _spotLight.GetComponent<FogLightResponse>() : null;
            if (_fogLight != null)
                _baseFogIntensity = _fogLight.FogIntensity;
        }

        /// <summary>
        /// Marked from afar: a tool in a dark car is even harder to find than coal in a field,
        /// since it lies among unmarked trash.
        /// </summary>
        protected override bool IsWorldMarkable => true;

        protected override void OnEquip()
        {
            ApplyImmediateState(_isOn.Value);
            FadeFog(false);
        }

        protected override void OnUnequip()
        {
            // 🐛 Hard snap, not just "stop and leave it": if the click-delay/flicker routine
            // gets cut mid-flight by a drop, it leaves _spotLight.enabled at whatever it
            // happened to be that frame — and since OnLightStateChanged already fired before
            // the drop, nothing else will ever re-apply the real _isOn state to a
            // dropped-in-world flashlight. Same bug GasLamp had; same fix.
            ApplyImmediateState(_isOn.Value);
            FadeFog(true);
        }

        protected override string UseHint => "LMB  ON / OFF";

        protected override void OnUseInternal()
        {
            if (!IsOwner) return;
            ToggleRpc();
            CameraShake.Local(CameraShake.Strength.Tiny, 0.2f);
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

        /// <summary>Hard snap used on spawn/equip/unequip — no click delay, no flicker replay, just the correct bit.</summary>
        private void ApplyImmediateState(bool state)
        {
            StopLightRoutine();
            SetSpotLightEnabled(state);
        }

        private async UniTaskVoid TurnOnRoutine()
        {
            StopLightRoutine();
            _lightRoutineCts = new CancellationTokenSource();
            var token = _lightRoutineCts.Token;

            if (_spotLight == null) return;

            SetSpotLightEnabled(false);

            if (_clickToggleDelay > 0f)
            {
                await Delay(_clickToggleDelay, token);
                if (token.IsCancellationRequested) return;
            }

            for (int i = 0; i < _flickerCount; i++)
            {
                SetSpotLightEnabled(true);
                await Delay(UnityEngine.Random.Range(_flickerMinDuration, _flickerMaxDuration), token);
                if (token.IsCancellationRequested) return;

                SetSpotLightEnabled(false);
                await Delay(UnityEngine.Random.Range(_flickerMinDuration, _flickerMaxDuration), token);
                if (token.IsCancellationRequested) return;
            }

            if (_flickerSettleDelay > 0f)
            {
                await Delay(_flickerSettleDelay, token);
                if (token.IsCancellationRequested) return;
            }

            SetSpotLightEnabled(true);
        }

        private async UniTaskVoid TurnOffRoutine()
        {
            StopLightRoutine();
            _lightRoutineCts = new CancellationTokenSource();
            var token = _lightRoutineCts.Token;

            if (_spotLight == null) return;

            if (_clickToggleDelay > 0f)
            {
                await Delay(_clickToggleDelay, token);
                if (token.IsCancellationRequested) return;
            }

            SetSpotLightEnabled(false);
        }

        /// <summary>
        /// Local only: while this machine carries the item (hand, pocket, ear) the fog glow fades out and the
        /// Volumetric flag drops (saves fog cost); on drop the flag returns and the glow fades back in.
        /// Other clients never run this, so they keep seeing the full volumetric beam.
        /// </summary>
        private void FadeFog(bool visible)
        {
            if (_fogLight == null) return;
            KillVolumetricTween();
            float target = visible ? _baseFogIntensity : 0f;
            if (visible) _fogLight.Volumetric = true;
            if (_volumetricFadeSeconds <= 0f)
            {
                _fogLight.FogIntensity = target;
                if (!visible) _fogLight.Volumetric = false;
                return;
            }
            _volumetricTween = DOTween.To(() => _fogLight.FogIntensity, v => _fogLight.FogIntensity = v, target, _volumetricFadeSeconds)
                .SetEase(Ease.InOutSine)
                .SetLink(gameObject)
                .OnComplete(() => { if (!visible) _fogLight.Volumetric = false; });
        }

        private void KillVolumetricTween()
        {
            if (_volumetricTween != null && _volumetricTween.IsActive())
                _volumetricTween.Kill();
            _volumetricTween = null;
        }

        /// <summary>Single write path for _spotLight.enabled — every routine above goes through
        /// this instead of assigning enabled directly, so CurrentBrightnessFactor
        /// (IEmissiveLightSource) can never drift out of sync with what's actually applied to
        /// the Light.</summary>
        private void SetSpotLightEnabled(bool enabled)
        {
            _wantsLight = enabled;
            if (_spotLight == null) return;
            bool effective = enabled && !_beyondFarClip;
            _spotLight.enabled = effective;
            CurrentBrightnessFactor = effective ? 1f : 0f;
        }

        /// <summary>Server only, before Spawn: world-placed flashlights (landmark trails) must start lit
        /// regardless of the prefab's carried default. Replicates to clients through _isOn.</summary>
        public void Server_SetLitOnSpawn(bool lit) => _isOnByDefault = lit;

        /// <summary>
        /// Local only: a lying flashlight stays a spawned item (the interest service despawns it at 150 m),
        /// but its Light is switched off just past the local camera's far clip, where nobody can see the beam anyway.
        /// </summary>
        private void Update()
        {
            if (_spotLight == null || IsHeld.Value) return;
            _farClipTimer -= Time.unscaledDeltaTime;
            if (_farClipTimer > 0f) return;
            _farClipTimer = FarClipCheckSeconds;

            Camera cam = Camera.main;
            if (cam == null) return;
            float far = SphericalFarClip.TryGetRadius(cam, out float sphere) ? sphere : cam.farClipPlane;
            float limit = far + FarClipMargin;
            // 10 m hysteresis so the beam doesn't flicker on the boundary.
            float sqr = (cam.transform.position - transform.position).sqrMagnitude;
            bool beyond = _beyondFarClip ? sqr > (limit - 10f) * (limit - 10f) : sqr > limit * limit;
            if (beyond == _beyondFarClip) return;
            _beyondFarClip = beyond;
            SetSpotLightEnabled(_wantsLight);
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
