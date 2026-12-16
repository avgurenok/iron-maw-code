using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Manages IDraggable interactions for the local player. PlayerInteractor calls BeginDragOn()
    /// with the InteractionPredictor's winner. While IsHolding, PlayerCameraController freezes and
    /// forwards look delta via CurrentDeltaY. Released on E-release, Cancel, or losing the hold.
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public class DraggableController : NetworkBehaviour
    {
        [Header("Debug")]
        [SerializeField] private bool _debugLog = false;

        public bool IsHolding { get; private set; }

        /// <summary>
        /// Written by PlayerCameraController each LateUpdate while IsHolding.
        /// Read by LateUpdate here (runs after camera, same loop).
        /// </summary>
        public float CurrentDeltaY { get; set; }

        private IDraggable _activeDraggable;

        private IInputReadService Input => _input.Value;
        private readonly Lazy<IInputReadService> _input =
            new(() => ServiceLocator.Resolve<IInputReadService>());

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            if (!IsOwner || !IsLocalPlayer) return;

            Input.OnPlayerInteractReleased += TryEndDrag;
            Input.OnPlayerCancel += TryEndDrag;
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            if (!IsOwner || !IsLocalPlayer) return;

            Input.OnPlayerInteractReleased -= TryEndDrag;
            Input.OnPlayerCancel -= TryEndDrag;

            ForceEndDrag();
        }

        private void LateUpdate()
        {
            if (!IsOwner || !IsLocalPlayer) return;
            if (!IsHolding || _activeDraggable == null) return;

            // Check IsHeldByMe (local), NOT CanDrag (network) — CanDrag flips to false
            // the moment OccupyServerRpc round-trips back, which is exactly when WE are
            // holding it. Checking CanDrag here would force-release every successful grab.
            if (!_activeDraggable.IsHeldByMe)
            {
                if (_debugLog) Debug.Log("[DraggableController] IsHeldByMe=false — force releasing.");
                ForceEndDrag();
                return;
            }

            _activeDraggable.DragTick(CurrentDeltaY);
        }

        /// <summary>
        /// Called by PlayerInteractor when InteractionPredictor resolved an IDraggable
        /// as the current winner and E was pressed. Returns true if the grab succeeded.
        /// </summary>
        public bool BeginDragOn(IDraggable target)
        {
            if (!IsSpawned || !IsOwner || !IsLocalPlayer) return false;
            if (IsHolding) { if (_debugLog) Debug.Log("[DraggableController] BeginDragOn: already holding."); return false; }
            if (target == null) return false;

            if (!target.CanDrag)
            {
                if (_debugLog) Debug.Log($"[DraggableController] BeginDragOn: CanDrag=false ({(target as UnityEngine.Object)?.name}).");
                return false;
            }

            _activeDraggable = target;
            IsHolding = true;
            _activeDraggable.BeginDrag();

            if (_debugLog) Debug.Log($"[DraggableController] BeginDrag on {(target as UnityEngine.Object)?.name}");
            return true;
        }

        private void TryEndDrag()
        {
            if (!IsHolding || _activeDraggable == null) return;
            if (_debugLog) Debug.Log("[DraggableController] TryEndDrag.");
            _activeDraggable.EndDrag();
            _activeDraggable = null;
            IsHolding = false;
        }

        private void ForceEndDrag()
        {
            if (_activeDraggable != null)
            {
                _activeDraggable.EndDrag();
                _activeDraggable = null;
            }
            IsHolding = false;
        }
    }
}