using Avgurenok.API;
using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Per-player status applied by an Adrenalin injection (self or teammate). Server-owned
    /// NetworkVariable plus multipliers that PlayerController, PlayerStamina and FrostAnomalyZone
    /// read independently; grants freeze immunity. The owner hears a 2D loop driven by the
    /// NetworkVariable (not an RPC), so it survives late-join/respawn.
    /// OnInjectionPulse fires on every injection, including re-injections mid-boost, which
    /// IsBoosted cannot signal (true to true does not fire OnValueChanged).
    /// </summary>
    public class AdrenalinBoostState : NetworkBehaviour, IHighlightable, IRuntimable
    {
        [Header("Outline Target")]
        [Tooltip("Player mesh highlighted when the syringe is ready to apply to this player.")]
        [SerializeField, RequiredValue] private Transform _outlineMeshRoot;

        [Header("Boost")]
        [SerializeField] private float _duration = 25f;
        [Tooltip("Walk/run speed multiplier while the boost is active.")]
        [SerializeField, Range(1f, 1.5f)] private float _speedMultiplier = 1.12f;
        [Tooltip("Stamina drain multiplier; below 1 slows drain.")]
        [SerializeField, Range(0.1f, 1f)] private float _staminaDrainMultiplier = 0.4f;
        [Tooltip("Stamina recovery multiplier; above 1 speeds up recovery.")]
        [SerializeField, Range(1f, 4f)] private float _staminaRecoveryMultiplier = 2f;

        [Header("Loop SFX (2D, owner-client-only)")]
        [Tooltip("Looping hum for the whole boost. Played and stopped ONLY on the owner; teammates and spectators do not hear it.")]
        [SerializeField] private SFXType _loopSfx = SFXType.None;
        [SerializeField, Range(0f, 1f)] private float _loopVolume = 0.5f;
        [Tooltip("Fade-out when the boost expires so it does not cut off abruptly.")]
        [SerializeField] private float _loopFadeOutDuration = 1.5f;

        private readonly NetworkVariable<bool> _isBoostedNet = new(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server
        );

        // Increments on EVERY Apply() call, even re-injections mid-boost — see class doc.
        private readonly NetworkVariable<int> _injectionPulseNet = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server
        );

        /// <summary>True for the full boost duration. FrostAnomalyZone must treat this as freeze-immunity.</summary>
        public bool IsBoosted => _isBoostedNet.Value;

        public float SpeedMultiplier => IsBoosted ? _speedMultiplier : 1f;
        public float StaminaDrainMultiplier => IsBoosted ? _staminaDrainMultiplier : 1f;
        public float StaminaRecoveryMultiplier => IsBoosted ? _staminaRecoveryMultiplier : 1f;

        /// <summary>Fires on EVERY injection, fresh or mid-boost. A moment-in-time signal with no gameplay authority.</summary>
        public event Action OnInjectionPulse;

        /// <summary>Fires only when the boost starts or expires, not on mid-boost re-injection.
        /// Use for state entry/exit; use OnInjectionPulse for per-injection beats.</summary>
        public event Action<bool> OnBoostedStateChanged;

        // No mesh here: the outline target is the player model, so an explicit root
        // replaces the default IHighlightable GetComponentsInChildren fallback.

        // Fallback when _outlineMeshRoot is unset: the character's skinned meshes (held items are not skinned).
        Renderer[] IHighlightable.GetOutlineRenderers()
        {
            if (_outlineMeshRoot != null) return _outlineMeshRoot.GetComponentsInChildren<Renderer>();
            var player = PlayerComponentsContainer.Of(this);
            Transform root = player != null ? player.transform : transform.root;
            return root.GetComponentsInChildren<SkinnedMeshRenderer>();
        }

        private readonly Lazy<IAudioWriteService> _audioService =
            new(() => ServiceLocator.Resolve<IAudioWriteService>());

        private CancellationTokenSource _boostCts;

        public override void OnNetworkSpawn()
        {
            _isBoostedNet.OnValueChanged += OnBoostedChanged;
            _injectionPulseNet.OnValueChanged += OnInjectionPulseChanged;

            // Only the local player's boost is registered; VoidDreadDirector needs exactly "mine".
            if (IsOwner) ServiceLocator.Resolve<IRuntimeRegistry>().Register(this);

            // Late-join/respawn catch-up — OnValueChanged only fires on the transition, not on spawn.
            if (IsOwner && _isBoostedNet.Value) StartLoopSfx();
        }

        public override void OnNetworkDespawn()
        {
            _isBoostedNet.OnValueChanged -= OnBoostedChanged;
            _injectionPulseNet.OnValueChanged -= OnInjectionPulseChanged;
            if (IsOwner && ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            _boostCts?.Cancel();
            _boostCts?.Dispose();
            _boostCts = null;

            // Hard stop, no fade — the object is going away regardless.
            if (IsOwner) StopLoopSfxImmediate();
        }

        /// <summary>
        /// Server-only; called by Adrenalin.UseServerRpc after its onset delay. Re-injecting
        /// refreshes the timer without stacking multipliers or restarting the loop.
        /// </summary>
        public void Apply()
        {
            if (!IsServer) return;

            _boostCts?.Cancel();
            _boostCts?.Dispose();
            _boostCts = new CancellationTokenSource();

            _isBoostedNet.Value = true; // no-op OnValueChanged if already true — see OnBoostedChanged guard
            _injectionPulseNet.Value++; // always fires OnValueChanged — a genuine value change every time
            RunDurationAsync(_boostCts.Token).Forget();
        }

        private async UniTaskVoid RunDurationAsync(CancellationToken token)
        {
            await UniTask.Delay(TimeSpan.FromSeconds(_duration), cancellationToken: token)
                .SuppressCancellationThrow();
            if (token.IsCancellationRequested) return;
            _isBoostedNet.Value = false;
        }

        /// <summary>Only real edges arrive here; true to true re-assignment does not fire OnValueChanged.</summary>
        private void OnBoostedChanged(bool previous, bool current)
        {
            OnBoostedStateChanged?.Invoke(current);

            if (!IsOwner) return;
            if (current) StartLoopSfx();
            else StopLoopSfxFaded();
        }

        /// <summary>Local relay — every subscriber (e.g. AdrenalinCameraFX) reacts to every injection, boosted-already or not.</summary>
        private void OnInjectionPulseChanged(int previous, int current) => OnInjectionPulse?.Invoke();

        private void StartLoopSfx()
        {
            if (_loopSfx == SFXType.None) return;
            _audioService.Value.PlaySFXLoop(_loopSfx, transform.position, _loopVolume, SFXRolloff.TwoD);
        }

        private void StopLoopSfxFaded()
        {
            if (_loopSfx == SFXType.None) return;
            _audioService.Value.FadeOutSFXLoop(_loopSfx, _loopFadeOutDuration);
        }

        private void StopLoopSfxImmediate()
        {
            if (_loopSfx == SFXType.None) return;
            _audioService.Value.StopSFXLoop(_loopSfx);
        }
    }
}