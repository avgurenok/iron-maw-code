using Avgurenok.API;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Single-use consumable that unlocks the nearest locked TrainDoor in range. On Use the owner proposes the
    /// door via UseServerRpc; the server re-validates range and lock state, unlocks through TrainDoorManager,
    /// and marks the key depleted, which auto-ejects it (like Adrenalin at zero uses). Unlocking never opens
    /// the door; that's still a separate Interact on it.
    /// </summary>
    public class TrainKey : HeldItemBase
    {
        [Header("Range")]
        [Tooltip("Maximum distance to a door for the key to unlock it.")]
        [SerializeField, Range(0.5f, 10f)] private float _unlockRange = 3f;

        private readonly NetworkVariable<bool> _isDepleted = new(
            false,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server
        );

        public bool IsDepleted => _isDepleted.Value;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _isDepleted.OnValueChanged += OnDepletedChanged;
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _isDepleted.OnValueChanged -= OnDepletedChanged;
        }

        /// <summary>Owner-only: eject the moment the server confirms depletion — mirrors Adrenalin's OnUsesLeftChanged.</summary>
        private void OnDepletedChanged(bool previous, bool current)
        {
            if (!IsOwner || !current) return;
            RaiseRequestForceDrop();
        }

        protected override string UseHint => IsDepleted ? null : "LMB  UNLOCK A DOOR";

        protected override void OnUseInternal()
        {
            if (!IsOwner || !IsUsableNow) return;

            // Already spent: a true no-op, sound included.
            if (IsDepleted)
            {
                SuppressUseSoundOnce();
                return;
            }

            TrainDoor nearestLockedDoor = FindNearestLockedDoorInRange();
            if (nearestLockedDoor == null)
            {
                // Silent so the key doesn't feel "used up" against thin air.
                SuppressUseSoundOnce();
                return;
            }

            ulong doorManagerNetId = nearestLockedDoor.OwningManagerNetworkObjectId;
            UseServerRpc(doorManagerNetId, nearestLockedDoor.DoorIndex);
        }

        private TrainDoor FindNearestLockedDoorInRange()
        {
            if (!ServiceLocator.Resolve<IRuntimeRegistry>().TryGetFirst(out IInteractionPredictor predictor))
                return null;

            TrainDoor candidate = predictor.FindNearest<TrainDoor>();
            if (candidate == null) return null;
            if (!candidate.IsLocked) return null;
            if (Vector3.Distance(transform.position, candidate.transform.position) > _unlockRange) return null;

            return candidate;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void UseServerRpc(ulong doorManagerNetworkObjectId, int doorIndex, RpcParams rpcParams = default)
        {
            if (_isDepleted.Value) return;

            if (!NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(
                    doorManagerNetworkObjectId, out NetworkObject managerObject))
                return;

            var doorManager = managerObject.GetComponent<TrainDoorManager>();
            if (doorManager == null || !doorManager.IsDoorLocked(doorIndex)) return;

            // Server re-checks range against the player's authoritative position (not the held key's transform).
            // 2x margin because the train moves and the RPC lags; an honest player shouldn't be refused.
            if (!Server_IsWithinUnlockRange(rpcParams.Receive.SenderClientId, doorManager, doorIndex)) return;

            doorManager.RequestUnlock(doorIndex);
            _isDepleted.Value = true;
        }

        private bool Server_IsWithinUnlockRange(ulong senderClientId, TrainDoorManager doorManager, int doorIndex)
        {
            if (!doorManager.TryGetDoorPosition(doorIndex, out Vector3 doorPosition)) return false;

            NetworkObject playerObject =
                NetworkManager.Singleton.SpawnManager.GetPlayerNetworkObject(senderClientId);
            if (playerObject == null) return false;

            return Vector3.Distance(playerObject.transform.position, doorPosition) <= _unlockRange * 2f;
        }

        /// <summary>
        /// Highlighted from afar as a safeguard: the key is the only item the run can't start without and
        /// the only one that can't be burned, so a key lost in the dark would soft-lock the session.
        /// </summary>
        protected override bool IsWorldMarkable => true;

        protected override void OnEquip() { }
        protected override void OnUnequip() { }
    }
}