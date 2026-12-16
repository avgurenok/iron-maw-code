using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Frost-freeze state for a single player: freeze/thaw lifecycle, frost visual and networked SFX.
    /// State lives in NetworkVariables because the server (FrostAnomalyZone / TrailHunter) reads its own copy,
    /// where owner-local fields are always false. Owner writes, everyone reads.
    /// Freezing never touches the transform: CharacterController stays enabled, only control is removed
    /// (SpeedMultiplier to 0, jump/crouch blocked) and look gets heavier. Gravity, void pull and train anchor
    /// deltas still flow through the same Move(), so the icy body slides instead of hanging invulnerable.
    /// Ice has no grip, so the void pulls it harder (VoidPullMultiplier); VoidExposureState shatters it near
    /// the horizon. VoiceProximityController muffles frozen players both ways.
    /// </summary>
    public class FrozenPlayerState : NetworkBehaviour
    {
        [Header("Freeze Ramp-Down")]
        [Tooltip("Time from BeginFreeze to full stop (seconds). Linear ramp, no easing.")]
        [SerializeField] private float _freezeRampDuration = 0.5f;

        [Header("Immunity After Thaw")]
        [Tooltip("Seconds the player is immune to re-entry after being thawed or shattered.")]
        [SerializeField] private float _immunityDuration = 8f;

        [Header("Frozen Look")]
        [Tooltip("Mouse sensitivity multiplier for a frozen player, NOT smoothing. " +
                 "1/3 means moving the mouse three times farther for the same turn; the camera still responds " +
                 "frame to frame. Not a damper on purpose: weight should be felt in the hands, not seen as lag. " +
                 "Applies to both axes and only to gameplay look; UI uses a different action map.")]
        [SerializeField, Range(0.05f, 1f)] private float _frozenLookMultiplier = 1f / 3f;

        [Header("Void Interaction")]
        [Tooltip("Void pull multiplier for a fully frozen body. " +
                 "A block of ice has no grip on the ground, so it is dragged faster than a living player.")]
        [SerializeField] private float _frozenPullMultiplier = 1.75f;

        [Header("Frost Visual — Bloom Lens Dirt")]
        [Tooltip("Target Bloom.lensDirtIntensity on a fully frozen player. Tune together with the lens dirt texture in the Volume profile.")]
        [SerializeField] private float _lensDirtTargetIntensity = 3f;

        [Header("Audio")]
        [Tooltip("Plays for EVERYONE on thaw, whether from a teammate's help or shattering at the horizon.")]
        [SerializeField] private SFXType _defrostSfx = SFXType.Defrost0;
        [SerializeField, Range(0f, 1f)] private float _defrostVolume = 1f;
        [Tooltip("Full volume below this distance, inaudible beyond _sfxMaxDistance.")]
        [SerializeField] private float _sfxMinDistance = 3f;
        [SerializeField] private float _sfxMaxDistance = 45f;

        private readonly NetworkVariable<bool> _isFrozenNet = new(
            false,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner);

        /// <summary>
        /// True for the whole ramp-down window, ahead of _isFrozenNet — lets FrostAnomalyZone
        /// avoid re-firing BeginFreezeRpc/the burst VFX every frame the player is still inside
        /// the trigger mid-ramp (IsFrozen alone would miss that whole window).
        /// </summary>
        private readonly NetworkVariable<bool> _isRampingDownNet = new(
            false,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner);

        private readonly NetworkVariable<bool> _isImmuneNet = new(
            false,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner);

        /// <summary>Read by the server in FrostAnomalyZone.TryFreezePlayer.</summary>
        public bool IsFrozen => _isFrozenNet.Value;

        /// <summary>
        /// Includes the ramp. The server checks THIS before re-freezing; VoiceProximityController before muffling.
        /// </summary>
        public bool IsFreezingOrFrozen => _isRampingDownNet.Value || _isFrozenNet.Value;

        /// <summary>Read by the server before re-freezing.</summary>
        public bool IsImmune => _isImmuneNet.Value;

        /// <summary>Local owner flag: body fully frozen. Cheaper than the NetworkVariable in Update.</summary>
        public bool IsMovementLocked { get; private set; }

        /// <summary>Speed multiplier, read by PlayerController.</summary>
        public float SpeedMultiplier { get; private set; } = 1f;

        /// <summary>Look multiplier, read by PlayerCameraController.</summary>
        public float LookMultiplier { get; private set; } = 1f;

        /// <summary>Read by VoidExposureState when integrating the void pull.</summary>
        public float VoidPullMultiplier => IsMovementLocked ? _frozenPullMultiplier : 1f;

        private bool _isRampingDown;
        private float _rampTimer;

        // Ramp in use: _freezeRampDuration by default, overridden per source (TrailHunter freezes much slower).
        private float _activeRampDuration;

        private Bloom _bloom;
        private bool _bloomResolved;
        private CancellationTokenSource _lensDirtFadeOutCts;
        private CancellationTokenSource _immunityCts;

        private readonly Lazy<IAudioWriteService> _audio =
            new(() => ServiceLocator.Resolve<IAudioWriteService>());

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            CancelLensDirtFadeOut();
            CancelImmunity();
        }

        private void Update()
        {
            if (!IsOwner || !_isRampingDown) return;
            TickRampDown();
        }

        private void TickRampDown()
        {
            _rampTimer += Time.deltaTime;
            float t = Mathf.Clamp01(_rampTimer / Mathf.Max(0.01f, _activeRampDuration));

            SpeedMultiplier = 1f - t; // Linear — no easing.

            // Legs lock fully but look only gets heavier: the frozen player can still see who approaches.
            LookMultiplier = Mathf.Lerp(1f, _frozenLookMultiplier, t);
            SetLensDirtIntensity(Mathf.Lerp(0f, _lensDirtTargetIntensity, t));

            if (t >= 1f) LockPlayer();
        }

        /// <summary>
        /// Flags only, no transform capture: the body stays a CharacterController-driven physical object without a driver.
        /// </summary>
        private void LockPlayer()
        {
            _isRampingDown = false;
            IsMovementLocked = true;

            // Fully-frozen values are declared here explicitly rather than inherited from the last ramp frame.
            SpeedMultiplier = 0f;
            LookMultiplier = _frozenLookMultiplier;

            // Order matters: set _isFrozenNet BEFORE clearing ramping so IsFreezingOrFrozen never drops to false.
            _isFrozenNet.Value = true;
            _isRampingDownNet.Value = false;
        }

        /// <summary>Resolved on first use: GlobalGameRenderingVolume may not be registered yet at OnNetworkSpawn.</summary>
        private Bloom ResolveBloomLazily()
        {
            if (_bloomResolved) return _bloom;
            _bloomResolved = true;

            if (!ServiceLocator.Resolve<IRuntimeRegistry>().TryGetFirst(out GlobalGameRenderingVolume globalVolume))
                return null;
            if (globalVolume.Volume == null || globalVolume.Volume.profile == null)
                return null;

            globalVolume.Volume.profile.TryGet(out _bloom);
            if (_bloom != null) _bloom.dirtIntensity.overrideState = true; // URP ignores writes otherwise.
            return _bloom;
        }

        private void SetLensDirtIntensity(float value)
        {
            Bloom bloom = ResolveBloomLazily();
            if (bloom == null) return;
            bloom.dirtIntensity.value = value;
        }

        // The OWNER writes the state, so for a full RTT after the RPC the server still reads "not frozen" and would
        // re-send every frame. This server-local latch closes that window; sole entry point for TrailHunter and anomalies.
        private const float ServerClaimLatchSeconds = 1.5f;
        private float _serverClaimLatchUntil = -1f;

        /// <summary>
        /// Server-only. Returns false if the target is already freezing, immune, or a claim from
        /// this frame's neighbours is still in flight. Never call BeginSlowFreezeRpc directly.
        /// </summary>
        public bool Server_TryBeginSlowFreeze(float rampSeconds)
        {
            if (!IsServer || !IsSpawned) return false;
            if (IsFreezingOrFrozen || IsImmune) return false;
            if (Time.time < _serverClaimLatchUntil) return false;

            _serverClaimLatchUntil = Time.time + ServerClaimLatchSeconds;
            BeginSlowFreezeRpc(rampSeconds, RpcTarget.Single(OwnerClientId, RpcTargetUse.Temp));
            return true;
        }

        // InvokePermission = Server is explicit on all freeze/thaw RPCs (default is Everyone): otherwise any client
        // could freeze anyone at will or self-thaw out of a Hunter catch, bypassing cooldown/immunity gating.

        [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
        public void BeginFreezeRpc(RpcParams rpcParams = default) => StartRamp(_freezeRampDuration);

        /// <summary>
        /// Same freeze with an arbitrary ramp; TrailHunter uses a much slower one so the player feels themselves seize up.
        /// </summary>
        [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
        public void BeginSlowFreezeRpc(float rampSeconds, RpcParams rpcParams = default) =>
            StartRamp(rampSeconds);

        private void StartRamp(float rampSeconds)
        {
            if (_isFrozenNet.Value || _isRampingDown) return; // race guard

            CancelLensDirtFadeOut();

            _activeRampDuration = Mathf.Max(0.01f, rampSeconds);
            _rampTimer = 0f;
            SpeedMultiplier = 1f;
            LookMultiplier = 1f;
            _isRampingDown = true;
            _isRampingDownNet.Value = true;
        }

        [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
        public void ThawRpc(RpcParams rpcParams = default)
        {
            if (!_isFrozenNet.Value && !_isRampingDown) return;

            ReleaseFromIce();
        }

        /// <summary>
        /// Called by VoidExposureState right at the event horizon. The ice shatters, returning control when it barely matters.
        /// </summary>
        public void Owner_ShatterFreeze()
        {
            if (!IsOwner) return;
            if (!_isFrozenNet.Value && !_isRampingDown) return;

            ReleaseFromIce();
        }

        private void ReleaseFromIce()
        {
            CancelFreeze();
            StartImmunity();
            Owner_PlayDefrostSfx();
        }

        // Owner plays locally at once and sends to others; each side uses its own transform (NetworkTransform keeps them in sync).
        private void Owner_PlayDefrostSfx()
        {
            if (!IsOwner) return;

            PlayDefrostSfxLocal();
            PlayDefrostSfxRpc();
        }

        [Rpc(SendTo.NotMe, InvokePermission = RpcInvokePermission.Owner)]
        private void PlayDefrostSfxRpc(RpcParams rpcParams = default) => PlayDefrostSfxLocal();

        private void PlayDefrostSfxLocal()
        {
            var rolloff = new SFXRolloff(_sfxMinDistance, _sfxMaxDistance, AudioRolloffMode.Linear);
            _audio.Value.PlaySFX(_defrostSfx, transform.position, _defrostVolume, rolloff);
        }

        private void CancelFreeze()
        {
            _isRampingDown = false;
            IsMovementLocked = false;
            _isRampingDownNet.Value = false;
            _isFrozenNet.Value = false;
            SpeedMultiplier = 1f;
            LookMultiplier = 1f;

            StartLensDirtFadeOut();
        }

        /// <summary>
        /// Fades lensDirtIntensity from its current value to 0 over _freezeRampDuration. A re-freeze cancels it.
        /// </summary>
        private void StartLensDirtFadeOut()
        {
            CancelLensDirtFadeOut();
            _lensDirtFadeOutCts = new CancellationTokenSource();
            RunLensDirtFadeOutAsync(_lensDirtFadeOutCts.Token).Forget();
        }

        private async UniTaskVoid RunLensDirtFadeOutAsync(CancellationToken token)
        {
            Bloom bloom = ResolveBloomLazily();
            if (bloom == null) return;

            float startValue = bloom.dirtIntensity.value;
            float elapsed = 0f;

            while (elapsed < _freezeRampDuration)
            {
                if (token.IsCancellationRequested) return;
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / _freezeRampDuration);
                SetLensDirtIntensity(Mathf.Lerp(startValue, 0f, t));
                await UniTask.Yield(PlayerLoopTiming.Update, token).SuppressCancellationThrow();
            }

            if (!token.IsCancellationRequested) SetLensDirtIntensity(0f);
        }

        private void CancelLensDirtFadeOut()
        {
            _lensDirtFadeOutCts?.Cancel();
            _lensDirtFadeOutCts?.Dispose();
            _lensDirtFadeOutCts = null;
        }

        private void StartImmunity()
        {
            CancelImmunity();
            _immunityCts = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);
            RunImmunityAsync(_immunityCts.Token).Forget();
        }

        /// <summary>The flag must clear on every outcome: stuck immunity makes the player invulnerable forever.</summary>
        private async UniTaskVoid RunImmunityAsync(CancellationToken token)
        {
            _isImmuneNet.Value = true;

            bool canceled = await UniTask.Delay(TimeSpan.FromSeconds(_immunityDuration),
                cancellationToken: token).SuppressCancellationThrow();

            if (canceled) return;
            if (IsSpawned && IsOwner) _isImmuneNet.Value = false;
        }

        private void CancelImmunity()
        {
            _immunityCts?.Cancel();
            _immunityCts?.Dispose();
            _immunityCts = null;
        }
    }
}