using Avgurenok.API;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Network authority for all doors on the train.
    ///
    /// ─── Why one manager instead of NetworkObject per door ───────────────────────
    /// Child NetworkObjects under a parent NetworkObject are tricky in NGO —
    /// they require careful spawn ordering and AutoObjectParentSync = false.
    /// One manager with a NetworkList is simpler, cheaper, and avoids the
    /// nested-NetworkObject headache entirely. 👍
    ///
    /// ─── Data flow ───────────────────────────────────────────────────────────────
    ///   Player presses E
    ///     → TrainDoor.Interact()
    ///       → TrainDoorManager.RequestToggle(index)         [owner → server RPC]
    ///         → Server toggles _doorStates[index]
    ///           → NetworkList OnListChanged fires on all clients
    ///             → TrainDoor.ApplyState(newValue)          [visual update]
    ///
    ///   TrainKey used on a locked door
    ///     → TrainDoorManager.RequestUnlock(index)           [owner → server RPC]
    ///       → Server flips _doorLockStates[index] to unlocked
    ///         → NetworkList OnListChanged fires on all clients
    ///           → TrainDoor.ApplyLockState(false)           [visual/interaction update]
    ///           → OnDoorUnlocked event fires
    ///
    /// States are stored as byte (0/1) rather than bool, which is safer across NGO versions.
    ///
    /// ─── Setup ───────────────────────────────────────────────────────────────────
    /// 1. Add TrainDoorManager to the train's root GameObject (same one with NetworkObject).
    /// 2. Assign all TrainDoor components in _doors in the Inspector (order matters → index).
    /// 3. All doors start closed by default.
    /// 4. Doors listed in _initiallyLockedDoorIndices also start locked — TrainKey.RequestUnlock
    ///    is the only way to clear a lock, and it's permanent for the rest of the session.
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    public class TrainDoorManager : NetworkBehaviour, IRuntimable
    {
        [Header("Doors")]
        [Tooltip("All TrainDoor components on this train, in order. Index = door ID.")]
        [SerializeField] private List<TrainDoor> _doors = new();

        // byte: 0 = closed, 1 = open. bool isn't always supported cleanly in NetworkList.
        private readonly NetworkList<byte> _doorStates = new();

        // byte: 0 = locked, 1 = unlocked. Separate list from _doorStates on purpose —
        // lock and open/close are orthogonal (a door can be unlocked-but-closed). Once
        // unlocked a door never re-locks for the rest of the session. 🔓
        private readonly NetworkList<byte> _doorLockStates = new();
        private readonly Lazy<IRuntimeRegistry> _runtimeRegistry =
            new(()=>ServiceLocator.Resolve<IRuntimeRegistry>());

        [Header("Locking")]
        [Tooltip("Doors listed here start LOCKED and require TrainKey to unlock. Any door not listed here starts unlocked. Index must match a valid slot in _doors.")]
        [SerializeField] private List<int> _initiallyLockedDoorIndices = new();

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            if (IsServer)
                InitializeServerState();

            // All clients (including host) subscribe to state changes. 🔗
            _doorStates.OnListChanged += OnDoorStateChanged;
            _doorLockStates.OnListChanged += OnDoorLockStateChanged;

            // Initialize each door with its index so it can call back to us.
            for (int i = 0; i < _doors.Count; i++)
            {
                if (_doors[i] != null)
                    _doors[i].Initialize(this, i);
            }

            // Late-joining clients: apply the current state immediately.
            ApplyAllStates();

            _runtimeRegistry.Value?.Register(this);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _doorStates.OnListChanged -= OnDoorStateChanged;
            _doorLockStates.OnListChanged -= OnDoorLockStateChanged;
            _runtimeRegistry.Value?.Unregister(this);
        }

        /// <summary>
        /// Fires on EVERY machine (server and each client independently — NetworkList.OnListChanged
        /// runs everywhere) exactly
        /// once per door, the instant that door transitions locked→unlocked. Never fires again for
        /// the same door (locks are one-way for the session — see class doc). Carries the door's
        /// index purely for logging/diagnostics; listeners usually
        /// only care that ANY door unlocked, not which one.
        /// </summary>
        public event Action<int> OnDoorUnlocked;

        /// <summary>
        /// Any client calls this when the player interacts with a door.
        /// Forwards to the server to toggle the authoritative state.
        /// </summary>
        public void RequestToggle(int doorIndex)
        {
            if (doorIndex < 0 || doorIndex >= _doors.Count) return;
            ToggleDoorServerRpc(doorIndex);
        }

        /// <summary>
        /// World position of a door, so the server can re-validate player distance on key use
        /// (the client-side check in TrainKey stays for responsiveness).
        /// </summary>
        public bool TryGetDoorPosition(int doorIndex, out Vector3 position)
        {
            position = default;
            if (doorIndex < 0 || doorIndex >= _doors.Count || _doors[doorIndex] == null) return false;

            position = _doors[doorIndex].transform.position;
            return true;
        }

        /// <summary>True if the door still requires TrainKey. Owner-side gate for TrainKey's own use logic.</summary>
        public bool IsDoorLocked(int doorIndex)
        {
            if (doorIndex < 0 || doorIndex >= _doorLockStates.Count) return false;
            return _doorLockStates[doorIndex] == 0;
        }

        /// <summary>
        /// Called by TrainKey.OnUseInternal (owner client) when a key is spent on a door.
        /// Forwards to the server, which is the sole writer of _doorLockStates.
        /// </summary>
        public void RequestUnlock(int doorIndex)
        {
            if (doorIndex < 0 || doorIndex >= _doors.Count) return;
            UnlockDoorServerRpc(doorIndex);
        }

        private void InitializeServerState()
        {
            _doorStates.Clear();
            _doorLockStates.Clear();

            for (int i = 0; i < _doors.Count; i++)
            {
                _doorStates.Add(0); // All doors start closed. 🚪
                _doorLockStates.Add(_initiallyLockedDoorIndices.Contains(i) ? (byte)0 : (byte)1);
            }
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void ToggleDoorServerRpc(int doorIndex, RpcParams _ = default)
        {
            if (doorIndex < 0 || doorIndex >= _doorStates.Count) return;

            // 🔒 Server-authoritative lock check — TrainDoor's own CanInteract check is a
            // client-side courtesy (reject SFX), never trust it: a stale/hacked client could
            // still fire this RPC directly against a door it hasn't unlocked yet.
            if (doorIndex < _doorLockStates.Count && _doorLockStates[doorIndex] == 0) return;

            byte current = _doorStates[doorIndex];
            _doorStates[doorIndex] = current == 0 ? (byte)1 : (byte)0;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void UnlockDoorServerRpc(int doorIndex, RpcParams _ = default)
        {
            if (doorIndex < 0 || doorIndex >= _doorLockStates.Count) return;

            // Idempotent — a race between two players using a key on the same door
            // (or a duplicate RPC) never double-fires anything observable.
            if (_doorLockStates[doorIndex] == 1) return;
            _doorLockStates[doorIndex] = 1;
        }

        private void OnDoorStateChanged(NetworkListEvent<byte> changeEvent)
        {
            if (changeEvent.Type != NetworkListEvent<byte>.EventType.Value) return;

            int index = changeEvent.Index;
            bool isOpen = changeEvent.Value == 1;

            ApplyStateToDoor(index, isOpen);
        }

        private void OnDoorLockStateChanged(NetworkListEvent<byte> changeEvent)
        {
            if (changeEvent.Type != NetworkListEvent<byte>.EventType.Value) return;

            bool unlocked = changeEvent.Value == 1;
            ApplyLockStateToDoor(changeEvent.Index, unlocked);

            // 🔓 Locks are one-way (see class doc) — Value==1 here always means "just unlocked",
            // never "re-locked", so no extra previous-value check is needed to avoid double-firing.
            if (unlocked)
                OnDoorUnlocked?.Invoke(changeEvent.Index);
        }

        /// <summary>
        /// Apply all current states — used on late join or reconnect.
        /// </summary>
        private void ApplyAllStates()
        {
            for (int i = 0; i < _doorStates.Count && i < _doors.Count; i++)
                ApplyStateToDoor(i, _doorStates[i] == 1);

            for (int i = 0; i < _doorLockStates.Count && i < _doors.Count; i++)
                ApplyLockStateToDoor(i, _doorLockStates[i] == 1);
        }

        private void ApplyStateToDoor(int index, bool open)
        {
            if (index < 0 || index >= _doors.Count) return;
            if (_doors[index] == null) return;

            _doors[index].ApplyState(open);
        }

        private void ApplyLockStateToDoor(int index, bool unlocked)
        {
            if (index < 0 || index >= _doors.Count) return;
            if (_doors[index] == null) return;

            _doors[index].ApplyLockState(!unlocked);
        }
    }
}