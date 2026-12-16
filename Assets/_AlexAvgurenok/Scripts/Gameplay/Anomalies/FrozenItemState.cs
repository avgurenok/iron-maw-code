using Cysharp.Threading.Tasks;
using System.Threading;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Attached to any world item that can be frozen in place by the Frost anomaly.
    /// When FreezeInWorldSpaceRpc fires on the owner:
    ///  • _isFreezingGuardNet flips true immediately: a re-entry guard so FrostAnomalyZone
    ///    can't re-fire the RPC mid-slowdown. It is NOT the public IsFrozen.
    ///  • Velocity falls off linearly over _freezeSlowdownDuration while NetworkTransform stays
    ///    enabled, so observers see the same slowdown through normal interpolation.
    ///  • Only then the Rigidbody goes kinematic with all constraints frozen, NetworkTransform
    ///    goes dormant, the pose is broadcast, and IsFrozen flips true (observers snap on that flip,
    ///    after the pose is already written).
    /// A frozen item can be picked up: the new owner calls Owner_Thaw() before equipping, and it
    /// will freeze again if dropped into a zone. Collisions stay on (PhysX does not depenetrate
    /// kinematic bodies) so the interaction ray can still find it.
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    [RequireComponent(typeof(NetworkObject))]
    public class FrozenItemState : NetworkBehaviour
    {
        [Header("Freeze Slowdown")]
        [Tooltip("Linear velocity falloff to zero before the item locks kinematic (seconds). Mirrors FrozenPlayerState's ramp.")]
        [SerializeField] private float _freezeSlowdownDuration = 1.1f;

        /// <summary>
        /// Internal re-entry guard only — flips true the instant FreezeInWorldSpaceRpc is
        /// accepted, well before physics locks. Deliberately NOT what IsFrozen exposes, and
        /// NOT subscribed to for any visual/snap logic — see class doc.
        /// </summary>
        private readonly NetworkVariable<bool> _isFreezingGuardNet = new(
            false,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner
        );

        /// <summary>
        /// True only once physics is actually locked kinematic. Replicated to all clients —
        /// observers snap the item to the frozen pose exactly on this transition (the pose
        /// NetworkVariables are always written before this flips, never after). 🔒
        /// </summary>
        private readonly NetworkVariable<bool> _isFrozenNet = new(
            false,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner
        );

        private readonly NetworkVariable<Vector3> _frozenWorldPosition = new(
            Vector3.zero,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner
        );

        private readonly NetworkVariable<Quaternion> _frozenWorldRotation = new(
            Quaternion.identity,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner
        );

        /// <summary>Server checks this before re-firing the freeze RPC. Only true once physics is actually locked. ✅</summary>
        public bool IsFrozen => _isFrozenNet.Value;

        /// <summary>
        /// True from the moment FreezeInWorldSpaceRpc is accepted through to full physics lock —
        /// FrostAnomalyZone must check THIS (not IsFrozen) before re-triggering, or it'll refire
        /// the burst VFX/RPC every frame the item is still inside the trigger during slowdown.
        /// </summary>
        public bool IsFreezingOrFrozen => _isFreezingGuardNet.Value;

        /// <summary>Subscribe to play visual/audio effects on freeze. Fires on all clients.</summary>
        public event System.Action OnFrozen;

        private Rigidbody _rb;
        private Unity.Netcode.Components.NetworkTransform _networkTransform;
        private RigidbodyInterpolation _ownerInterpolation;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _rb = GetComponent<Rigidbody>();
            _ownerInterpolation = _rb.interpolation;
            _networkTransform = GetComponent<Unity.Netcode.Components.NetworkTransform>();

            // Non-owners: snap to frozen pose when server confirms freeze. 📌
            _isFrozenNet.OnValueChanged += OnFrozenNetChanged;

            // Edge case: item spawned already frozen (e.g. loaded from save).
            if (_isFrozenNet.Value && !IsOwner)
                SnapToFrozenPose();
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _isFrozenNet.OnValueChanged -= OnFrozenNetChanged;
        }

        /// <summary>
        /// Server → Owner unicast. Only the internal guard flips immediately — physics locks
        /// (and IsFrozen flips) only after a linear velocity falloff over
        /// _freezeSlowdownDuration, mirroring FrozenPlayerState's player-side ramp instead
        /// of snapping the item dead on the spot.
        /// </summary>
        [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
        public void FreezeInWorldSpaceRpc(RpcParams rpcParams = default)
        {
            if (_isFreezingGuardNet.Value) return;
            _isFreezingGuardNet.Value = true;

            RunSlowdownThenLockAsync(destroyCancellationToken).Forget();
        }

        private async UniTaskVoid RunSlowdownThenLockAsync(CancellationToken token)
        {
            Vector3 startVelocity = _rb.linearVelocity;
            Vector3 startAngularVelocity = _rb.angularVelocity;
            float elapsed = 0f;

            while (elapsed < _freezeSlowdownDuration)
            {
                if (token.IsCancellationRequested || _rb == null) return;
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / _freezeSlowdownDuration);

                _rb.linearVelocity = Vector3.Lerp(startVelocity, Vector3.zero, t);
                _rb.angularVelocity = Vector3.Lerp(startAngularVelocity, Vector3.zero, t);

                await UniTask.Yield(PlayerLoopTiming.FixedUpdate, token).SuppressCancellationThrow();
            }

            if (token.IsCancellationRequested) return;

            // Capture the pose the item settled into once fully slowed, THEN lock it.
            Vector3 capturedPosition = _rb.position;
            Quaternion capturedRotation = _rb.rotation;

            ApplyFreezeLocally(capturedPosition, capturedRotation);

            // Broadcast frozen pose BEFORE flipping IsFrozen — observers must never see
            // IsFrozen true with a stale/default pose still in the NetworkVariables.
            _frozenWorldPosition.Value = WorldOrigin.ToShared(capturedPosition);
            _frozenWorldRotation.Value = capturedRotation;
            _isFrozenNet.Value = true;

            OnFrozen?.Invoke();
        }

        private void ApplyFreezeLocally(Vector3 position, Quaternion rotation)
        {
            _rb.linearVelocity = Vector3.zero;
            _rb.angularVelocity = Vector3.zero;

            // detectCollisions stays on so the pickup ray can still hit the frozen item.
            _rb.isKinematic = true;
            _rb.constraints = RigidbodyConstraints.FreezeAll;

            // Otherwise NetworkRigidbody restores isKinematic: UpdateOwnershipAuthority also runs from
            // NetworkTransform.InternalInitialization after session sync, not only on spawn.
            if (TryGetComponent(out Unity.Netcode.Components.NetworkRigidbody networkRigidbody))
                networkRigidbody.AutoUpdateKinematicState = false;

            transform.position = position;
            transform.rotation = rotation;

            // Sleep() rather than enabled = false: NGO ticks NetworkTransforms from a static registry
            // that ignores enabled, so a disabled one keeps costing every tick. See DormantNetworkTransform.
            if (_networkTransform is DormantNetworkTransform dormant) dormant.Sleep();
            else if (_networkTransform != null) _networkTransform.enabled = false;
        }

        /// <summary>
        /// Owner-only (the new owner after pickup). Thaws the item: wakes NetworkTransform, hands
        /// isKinematic back to NetworkRigidbody and clears the flags. Idempotent.
        /// </summary>
        public void Owner_Thaw()
        {
            if (!IsOwner || !_isFreezingGuardNet.Value) return;

            if (_rb != null)
            {
                _rb.constraints = RigidbodyConstraints.None;
                _rb.detectCollisions = true;
                _rb.interpolation = _ownerInterpolation;
            }

            if (TryGetComponent(out Unity.Netcode.Components.NetworkRigidbody networkRigidbody))
                networkRigidbody.AutoUpdateKinematicState = true;

            if (_networkTransform is DormantNetworkTransform dormant) dormant.Wake();
            else if (_networkTransform != null) _networkTransform.enabled = true;

            _isFrozenNet.Value = false;
            _isFreezingGuardNet.Value = false;
        }

        private void SnapToFrozenPose()
        {
            transform.position = WorldOrigin.FromShared(_frozenWorldPosition.Value);
            transform.rotation = _frozenWorldRotation.Value;

            // Visually kill any physics interpolation artefacts on observer side.
            if (_rb != null)
            {
                _rb.isKinematic = true;
                _rb.interpolation = RigidbodyInterpolation.None;
            }

            OnFrozen?.Invoke();
        }

        private void OnFrozenNetChanged(bool _, bool isFrozen)
        {
            if (!isFrozen && !IsOwner && _rb != null) _rb.interpolation = _ownerInterpolation; // thawed by the new owner
            if (!isFrozen || IsOwner) return;
            SnapToFrozenPose();
            OnFrozen?.Invoke();
        }
    }
}