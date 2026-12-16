using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Universal panic-button consumable. The server decrements _usesLeft on every accepted use
    /// (self, teammate, or wasted); at zero the item goes inert (no sound, animation, or RPC) and
    /// force-drops itself, though it can still be picked up again.
    /// Target: nearest teammate in range, else self. The boost itself lives in AdrenalinBoostState
    /// on the target; re-injecting refreshes, never stacks.
    /// Timing: use click, then the held action clip (owner plays locally, PlayInjectionAnimationRpc replays it
    /// on other clients), then a silent _effectOnsetDelay, then the server applies the effect and the stinger
    /// plays 2D on the receiving player only. The server waits the clip duration matching targetsTeammate.
    /// _isInjecting guards re-entrancy; IsLockedForUse blocks drop/switch during the sequence.
    /// Animation: HeldActionClipSO (self = into the left forearm, teammate = reach to their chest), beat "plunge".
    /// </summary>
    public class Adrenalin : HeldItemBase, IUseTargetPredictor
    {
        [Header("Uses")]
        [Tooltip("Total number of uses (self and teammate injections consume the same).")]
        [SerializeField, Range(1, 100)] private int _maxUses = 2;

        [Header("Timing")]
        [Tooltip("Silent dread beat AFTER the animation finishes, before the boost actually kicks in. Tune sound design around this gap.")]
        [SerializeField] private float _effectOnsetDelay = 1.2f;

        [Header("Animation (held action clips)")]
        [SerializeField, RequiredValue] private HeldActionClipSO _selfClip;
        [SerializeField, RequiredValue] private HeldActionClipSO _teammateClip;
        [Tooltip("Teammate shot: the body reaches for this height above the target's feet (m).")]
        [SerializeField, Min(0f)] private float _targetChestHeight = 1.05f;
        [Tooltip("Played where the needle goes in (beat 'plunge'), heard by everyone.")]
        [SerializeField] private SFXType _plungeSfx;

        private const string PlungeBeat = "plunge";
        private Action<string, int> _onBeat;
        private Transform _actionTarget;

        [Header("Effect Stinger (2D, local to the RECEIVING player only)")]
        [Tooltip("Played via IAudioWriteService.PlaySFX with SFXRolloff.TwoD: strictly 2D, no panning or distance falloff.")]
        [SerializeField] private SFXType _effectStingerSfx = SFXType.None;
        [SerializeField, Range(0f, 1f)] private float _effectStingerVolume = 0.85f;

        private readonly Lazy<IAudioWriteService> _audioService =
            new(() => ServiceLocator.Resolve<IAudioWriteService>());

        private readonly NetworkVariable<int> _usesLeft = new(
            0,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server
        );

        public int UsesLeft => _usesLeft.Value;
        public bool IsDepleted => _usesLeft.Value <= 0;

        private bool _isInjecting;
        private bool _useTargetRegistered;
        private bool _pendingForceDropOnDepleted;
        private CancellationTokenSource _injectionCts;

        private AdrenalinBoostState _predictedTarget;
        private Renderer[] _predictedTargetRenderers = Array.Empty<Renderer>();

        public event Action OnPredictedTargetChanged;

        /// <summary>Same gate as OnUseInternal's real no-op checks — a highlighted target
        /// must always match what pressing Use would actually do right now.</summary>
        public bool CanPredictTarget => IsOwner && IsUsableNow && !IsDepleted && !_isInjecting;

        Renderer[] IUseTargetPredictor.GetCurrentTargetRenderers() => _predictedTargetRenderers;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            if (IsServer) _usesLeft.Value = _maxUses;
            _usesLeft.OnValueChanged += OnUsesLeftChanged;
            HeldAction = new HeldActionRunner(_selfClip, _teammateClip);
            _onBeat ??= OnActionBeat;
        }

        // Only the injector's camera jolts; the effect itself comes later.
        private void OnActionBeat(string beat, int iteration)
        {
            if (beat != PlungeBeat) return;
            if (IsOwner) CameraShake.Local(CameraShake.Strength.Medium, 0.4f);
            if (_plungeSfx != SFXType.None) _audioService.Value.PlaySFX(_plungeSfx, SFXBus.Body, transform.position);
        }

        public override bool TryGetHeldActionTarget(out Vector3 worldPoint)
        {
            worldPoint = _actionTarget != null ? _actionTarget.position + Vector3.up * _targetChestHeight : default;
            return _actionTarget != null;
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _usesLeft.OnValueChanged -= OnUsesLeftChanged;
            HeldAction?.Stop(instant: true);
            _injectionCts?.Cancel();
            _injectionCts?.Dispose();
            _injectionCts = null;
            SetUseTargetRegistered(false);
        }

        /// <summary>Owner-only: OutlineRendererFeature finds in-hand use-target items through the runtime registry.</summary>
        private void SetUseTargetRegistered(bool registered)
        {
            if (registered == _useTargetRegistered) return;
            if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry)) return;
            _useTargetRegistered = registered;
            if (registered) registry.Register<IUseTargetPredictor>(this);
            else registry.Unregister<IUseTargetPredictor>(this);
        }

        /// <summary>
        /// Re-resolves the syringe's would-be target every frame while owned — a
        /// teammate walking in/out of range must update the outline live, not only
        /// at the moment Use is pressed. Mirrors InteractionPredictor's own polling.
        /// </summary>
        private void Update()
        {
            // State-driven, not OnEquip-driven: ownership can land after the equip callback.
            SetUseTargetRegistered(IsOwner && IsUsableNow);
            HeldAction?.Tick(Time.deltaTime, _onBeat);
            if (!IsOwner) return;
            TickTargetPrediction();
        }

        private void OnDisable() => SetUseTargetRegistered(false);

        private void TickTargetPrediction()
        {
            AdrenalinBoostState resolved = CanPredictTarget
                ? PlayerComponentsContainer.Of(this)?.InteractionPredictor.FindNearest<AdrenalinBoostState>()
                : null;

            if (ReferenceEquals(resolved, _predictedTarget)) return;

            _predictedTarget = resolved;
            _predictedTargetRenderers = resolved is IHighlightable highlightable
                ? highlightable.GetOutlineRenderers()
                : Array.Empty<Renderer>();
            if (resolved != null && _predictedTargetRenderers.Length == 0)
                Debug.LogWarning($"[Adrenalin] Target {resolved.name} has no outline renderers.", resolved);

            OnPredictedTargetChanged?.Invoke();
        }

        /// <summary>
        /// Owner-client-only: latches that an eject is owed once uses hit zero. Does NOT
        /// fire RequestForceDrop immediately — the drop must wait until the current injection
        /// (if any) finishes and IsLockedForUse clears, see RunInjectionSequenceAsync's tail.
        /// Ejecting mid-animation would fight HeldItemController's own lock check.
        /// </summary>
        private void OnUsesLeftChanged(int previous, int current)
        {
            if (!IsOwner || current > 0) return;
            _pendingForceDropOnDepleted = true;
            if (!_isInjecting) RaiseRequestForceDrop();
        }

        /// <summary>
        /// Marked from afar: a tool in a dark car is even harder to find than coal in a field,
        /// since it lies among unmarked trash.
        /// </summary>
        protected override bool IsWorldMarkable => true;

        protected override void OnEquip() { }
        protected override void OnUnequip()
        {
            // 🚫 Dropping/switching mid-injection is already blocked via IsLockedForUse, but a
            // forced despawn (disconnect) can still tear this down mid-sequence — clean up quietly.
            _isInjecting = false;
            _injectionCts?.Cancel();
            HeldAction?.Stop(instant: true);
            SetUseTargetRegistered(false);
        }

        protected override string UseHint => IsDepleted ? null : "LMB  INJECT";

        protected override void OnUseInternal()
        {
            if (!IsOwner || !IsUsableNow || _isInjecting) return;

            // 🚫 Fully depleted — true no-op, sound included. HeldItemBase.OnUse() always
            // plays the use-click after this returns unless we explicitly suppress it.
            if (IsDepleted)
            {
                SuppressUseSoundOnce();
                return;
            }

            var predictor = PlayerComponentsContainer.Of(this)?.InteractionPredictor;
            AdrenalinBoostState teammate = predictor != null
                ? predictor.FindNearest<AdrenalinBoostState>()
                : null;

            bool targetsTeammate = teammate != null;
            ulong targetNetId = targetsTeammate
                ? teammate.NetworkObjectId // Boost state sits on a child; NetworkBehaviour resolves the parent NetworkObject.
                : ulong.MaxValue; // MaxValue = self

            _injectionCts = new CancellationTokenSource();
            RunInjectionSequenceAsync(targetsTeammate, targetNetId, _injectionCts.Token).Forget();
        }

        private HeldActionClipSO ClipFor(bool targetsTeammate) => targetsTeammate ? _teammateClip : _selfClip;

        /// <summary>Animation length for the given branch: always the clip's, never duplicated.</summary>
        private float GetAnimationDuration(bool targetsTeammate)
        {
            HeldActionClipSO clip = ClipFor(targetsTeammate);
            return clip != null ? clip.Duration : 0f;
        }

        private async UniTaskVoid RunInjectionSequenceAsync(bool targetsTeammate, ulong targetNetId, CancellationToken token)
        {
            _isInjecting = true;
            SetLockedForUse(true);

            UseServerRpc(targetsTeammate, targetNetId);

            PlayInjectionAnimation(targetsTeammate, targetNetId);
            bool cancelled = await UniTask.WaitWhile(() => HeldAction != null && HeldAction.IsPlaying, cancellationToken: token)
                .SuppressCancellationThrow();

            if (cancelled || token.IsCancellationRequested)
            {
                HeldAction?.Stop();
                FinishInjectionSequence();
                return;
            }

            await UniTask.Delay(System.TimeSpan.FromSeconds(_effectOnsetDelay), cancellationToken: token)
                .SuppressCancellationThrow();

            FinishInjectionSequence();
        }

        /// <summary>
        /// Starts the clip on THIS instance: the owner's local call and other clients replaying it via RPC. The teammate is
        /// kept for the body's reach (TryGetHeldActionTarget).
        /// </summary>
        private void PlayInjectionAnimation(bool targetsTeammate, ulong targetNetId)
        {
            _actionTarget = null;
            if (targetsTeammate && NetworkManager != null
                && NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(targetNetId, out NetworkObject target))
                _actionTarget = target.transform;
            HeldActionClipSO clip = ClipFor(targetsTeammate);
            if (clip == null || HeldAction == null) return;
            HeldAction.Play(clip);
        }

        /// <summary>
        /// Single exit point for RunInjectionSequenceAsync (both the cancelled and completed
        /// paths) — unlocks drop/switch, then acts on a force-drop latched by OnUsesLeftChanged
        /// while this was still running, so a depleting use never fights the lock mid-animation.
        /// </summary>
        private void FinishInjectionSequence()
        {
            _isInjecting = false;
            SetLockedForUse(false);

            if (!_pendingForceDropOnDepleted) return;
            _pendingForceDropOnDepleted = false;
            RaiseRequestForceDrop();
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void UseServerRpc(bool targetsTeammate, ulong targetNetworkObjectId, RpcParams rpcParams = default)
        {
            // 🎬 Cosmetic replication — every other client mirrors the exact same rig sequence the
            // owner already started playing locally. Fires unconditionally, ahead of the uses-left
            // gate below: a depleted/raced use still shouldn't freeze the needle for onlookers, since
            // the owner's own client already committed to playing it before this RPC was even sent.
            PlayInjectionAnimationRpc(targetsTeammate, targetNetworkObjectId);

            // 🛡️ Server is the actual authority on uses left — a client-side race (input
            // fired before the client learned _usesLeft hit 0) must not spend a use that
            // doesn't exist. Silently ignored; the client's own IsDepleted check already
            // handles the normal (non-race) case.
            if (_usesLeft.Value <= 0) return;
            _usesLeft.Value--;

            ApplyEffectAfterDelayAsync(targetsTeammate, targetNetworkObjectId, rpcParams.Receive.SenderClientId).Forget();
        }

        /// <summary>
        /// Replicates the rig animation to every client except the owner (who's already playing it
        /// locally with zero RPC latency) — no NetworkTransform on the needle, just a "run this
        /// scripted sequence" command executed identically on each client's own instance. Safe on
        /// the moving train precisely because nothing here syncs a world-space transform.
        /// </summary>
        [Rpc(SendTo.NotOwner, InvokePermission = RpcInvokePermission.Server)]
        private void PlayInjectionAnimationRpc(bool targetsTeammate, ulong targetNetworkObjectId)
        {
            PlayInjectionAnimation(targetsTeammate, targetNetworkObjectId);
        }

        /// <summary>
        /// Server-side timing mirrors the owner's local sequence (animation + onset delay) so the
        /// boost/thaw lands at the same felt moment regardless of which client is watching. Reads
        /// the same rig durations the owner's animation actually plays — self and teammate differ.
        /// </summary>
        private async UniTaskVoid ApplyEffectAfterDelayAsync(bool targetsTeammate, ulong targetNetworkObjectId, ulong senderClientId)
        {
            float totalDelay = GetAnimationDuration(targetsTeammate) + _effectOnsetDelay;
            await UniTask.Delay(System.TimeSpan.FromSeconds(totalDelay), cancellationToken: destroyCancellationToken)
                .SuppressCancellationThrow();

            NetworkObject targetObject = ResolveTarget(targetNetworkObjectId, senderClientId);
            if (targetObject == null) return;

            ApplyEffectToTarget(targetObject);
        }

        private NetworkObject ResolveTarget(ulong targetNetworkObjectId, ulong senderClientId)
        {
            if (targetNetworkObjectId != ulong.MaxValue)
            {
                NetworkManager.Singleton.SpawnManager.SpawnedObjects
                    .TryGetValue(targetNetworkObjectId, out var networkObject);
                return networkObject;
            }

            foreach (var kvp in NetworkManager.Singleton.SpawnManager.SpawnedObjects)
            {
                if (kvp.Value.OwnerClientId == senderClientId && kvp.Value.GetComponent<PlayerComponentsContainer>() != null)
                    return kvp.Value;
            }
            return null;
        }

        private void ApplyEffectToTarget(NetworkObject targetObject)
        {
            var targetPlayer = targetObject.GetComponent<PlayerComponentsContainer>();
            var boost = targetPlayer != null ? targetPlayer.AdrenalinBoost : null;
            boost?.Apply();

            // 🩹 No IsFrozen gate here on purpose — ThawRpc already no-ops safely if the
            // target is neither frozen nor mid-ramp. Gating on IsFrozen here would miss the
            // case where the target is mid-ramp-down (IsFrozen still false) when injected.
            var frozenState = targetPlayer != null ? targetPlayer.FrozenState : null;
            if (frozenState != null)
                frozenState.ThawRpc(RpcTarget.Single(targetObject.OwnerClientId, RpcTargetUse.Temp));

            PlayEffectStingerRpc(RpcTarget.Single(targetObject.OwnerClientId, RpcTargetUse.Temp));
        }

        [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
        private void PlayEffectStingerRpc(RpcParams rpcParams = default)
        {
            if (_effectStingerSfx == SFXType.None) return;
            _audioService.Value.PlaySFX(_effectStingerSfx, transform.position, _effectStingerVolume, SFXRolloff.TwoD);
        }
    }
}