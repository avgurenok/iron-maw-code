using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Server side of the Persecutor's Void pulling a free item (PersecutorFeeding). The server takes the item over like the
    /// pouch does (ownership, wake from dormancy, thaw, off the train frame), then either drags it as live physics or flies it
    /// kinematically into the Void. Everyone else follows the server's NetworkTransform.
    /// </summary>
    public abstract partial class HeldItemBase
    {
        /// <summary>
        /// Server: free to be pulled now. Held, pouched (hidden), already spoken for (altar well, knife burst), swallowed
        /// or on a harpoon rope items stay where they are; a held item goes in only with its holder, who drops it on death.
        /// </summary>
        public bool Server_CanBeVoidPulled =>
            IsServer && IsSpawned && !IsHeld.Value && !_pouchedLocally && !_serverConsumed && !_swallowedLocally && !_harpooned;

        /// <summary>Server: takes the item over for the pull. Idempotent; cheap once the server owns a live item.</summary>
        public void Server_TakeOverForVoid()
        {
            if (!IsServer || !IsSpawned) return;
            if (!IsOwner) NetworkObject.ChangeOwnership(Unity.Netcode.NetworkManager.ServerClientId);
            if (IsDormant || Activity.Value != WorldItemActivity.Live) WakeForInteraction();
            if (_frozenItemState != null && _frozenItemState.IsFreezingOrFrozen) _frozenItemState.Owner_Thaw();
            if (TrainSync != null && TrainSync.IsRelativeToTrain.Value) TrainSync.DetachFromTrain();
        }

        /// <summary>Server: live-physics drag toward the Void (acceleration, m/s²). Gravity and friction still apply.</summary>
        public void Server_VoidDrag(Vector3 acceleration)
        {
            if (!IsServer || !IsOwner || _rigidbody == null) return;
            if (_rigidbody.isKinematic)
            {
                _rigidbody.isKinematic = false;
                _rigidbody.collisionDetectionMode = _authoredCollisionMode;
            }
            _rigidbody.AddForce(acceleration, ForceMode.Acceleration);
        }

        /// <summary>Server: current speed of the item's body, m/s (0 when kinematic).</summary>
        public float Server_BodySpeed => _rigidbody != null && !_rigidbody.isKinematic ? _rigidbody.linearVelocity.magnitude : 0f;

        /// <summary>Server: the Void has it. Kinematic, colliders kept, the pose written by the caller every frame.</summary>
        public void Server_VoidCarry(Vector3 position, Quaternion rotation)
        {
            if (!IsServer || !IsOwner) return;
            if (_rigidbody != null && !_rigidbody.isKinematic)
            {
                _rigidbody.linearVelocity = Vector3.zero;
                _rigidbody.angularVelocity = Vector3.zero;
                _rigidbody.collisionDetectionMode = CollisionDetectionMode.Discrete;
                _rigidbody.isKinematic = true;
            }
            transform.SetPositionAndRotation(position, rotation);
        }
    }
}
