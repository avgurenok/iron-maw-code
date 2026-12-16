using Avgurenok.API;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Gathers everything the body needs for animation on the owner and shares it with everyone else. It animates
    /// nothing itself (PlayerBodyAnimator does), so owner and remote bodies are fed the SAME PlayerAnimNetState,
    /// with no separate local branch that could drift from the networked one.
    ///
    /// Velocity comes from PlayerController rather than position deltas: deltas include the train, inherited
    /// momentum and the void pull, so legs would run in place in a moving car. Written only on retro ticks.
    /// </summary>
    [DefaultExecutionOrder(150)] // after PlayerController(100) so its IsGrounded/velocity are from this frame
    public class PlayerAnimationSync : NetworkBehaviour
    {
        [SerializeField, RequiredValue] private PlayerController _player;
        [SerializeField, RequiredValue] private PlayerCameraController _cameraController;
        [SerializeField, RequiredValue] private HeldItemController _heldItems;
        [SerializeField, RequiredValue] private LadderClimbController _ladder;

        [Tooltip("Seconds off the ground before the body switches to falling. " +
                 "Suppresses Grounded flicker on steps and edges.")]
        [SerializeField] private float _fallGraceTime = 0.2f;

        private readonly NetworkVariable<PlayerAnimNetState> _netState = new(
            default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        // Velocity is measured on the moving prefab root — this module sits on Body.
        private Transform _rootCache;
        private Transform _root => _rootCache != null ? _rootCache : (_rootCache = PlayerComponentsContainer.Of(this).Root);

        private PlayerAnimNetState _localState;
        private int _jumpCount;
        private int _throwCount;
        private float _airTime;
        private bool _jumpedSinceGrounded;
        private HeldItemBase _lastHandItem;
        private Vector3 _lastStepPosition;

        private ulong _resolvedItemId;
        private HeldItemBase _resolvedItem;

        /// <summary>Current animation state, identical on the owner and remote clients.</summary>
        public PlayerAnimNetState State => IsOwner ? _localState : _netState.Value;

        public bool IsLocalOwner => IsSpawned && IsOwner;

        /// <summary>Owner: clearing a track blockage by hand (TrackBlockage sets it while E is held on it).</summary>
        public bool Owner_Digging { get; set; }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            if (!IsOwner) return;

            _player.OnJumpStart += HandleJumpStart;
            _lastStepPosition = _root.position;
            // Publish immediately, or a late joiner sees default (airborne) until the first tick.
            Capture(0f);
            _netState.Value = _localState;
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            if (IsOwner) _player.OnJumpStart -= HandleJumpStart;
        }

        private void HandleJumpStart()
        {
            _jumpCount++;
            _jumpedSinceGrounded = true;
        }

        private void Update()
        {
            if (!IsSpawned || !IsOwner) return;

            _airTime = _player.IsGrounded ? 0f : _airTime + Time.deltaTime;
            if (_player.IsGrounded) _jumpedSinceGrounded = false;

            if (!RetroAnimationClock.Ticked) return;

            Capture(RetroAnimationClock.StepDeltaTime);
            if (!_netState.Value.Equals(_localState))
                _netState.Value = _localState;
        }

        private void Capture(float stepDelta)
        {
            bool climbing = _ladder.IsClimbing;
            StationOperatorController station = PlayerComponentsContainer.Of(this).StationOperator;
            bool operating = station != null && station.IsOperating;
            Vector3 worldVelocity;

            if (operating)
            {
                // CC is off; the device reports the body's own walk around it (no train in it).
                worldVelocity = station.OperatorVelocity;
            }
            else if (climbing)
            {
                // CC is disabled so LocomotionVelocity is stale; use actual movement along the rungs.
                Vector3 moved = _root.position - _lastStepPosition;
                worldVelocity = stepDelta > 0f && !WorldOrigin.IsJump(moved) ? moved / stepDelta : Vector3.zero;
                worldVelocity.x = worldVelocity.z = 0f;
            }
            else
            {
                worldVelocity = _player.LocomotionVelocity;
            }
            _lastStepPosition = _root.position;

            Vector3 local = _root.InverseTransformDirection(worldVelocity);

            HeldItemBase hand = _heldItems.HandItem;
            if (_lastHandItem != null && hand != _lastHandItem && _lastHandItem.CurrentSlot.Value == HeldSlot.Dropped)
                _throwCount++;
            _lastHandItem = hand;

            bool grounded = _player.IsGrounded || (!_jumpedSinceGrounded && _airTime < _fallGraceTime);

            var flags = PlayerAnimNetState.StateFlags.None;
            if (grounded || climbing || operating) flags |= PlayerAnimNetState.StateFlags.Grounded;
            if (climbing) flags |= PlayerAnimNetState.StateFlags.Climbing;
            if (hand != null && hand.Size == ItemSize.Big) flags |= PlayerAnimNetState.StateFlags.Carrying;
            if (Owner_Digging && !climbing && !operating) flags |= PlayerAnimNetState.StateFlags.Digging;

            _localState = new PlayerAnimNetState
            {
                VelX = PlayerAnimNetState.PackVelocity(local.x),
                VelY = PlayerAnimNetState.PackVelocity(local.y),
                VelZ = PlayerAnimNetState.PackVelocity(local.z),
                Pitch = (sbyte)Mathf.Clamp(Mathf.RoundToInt(_cameraController.Pitch), -90, 90),
                MoveState = _player.MoveState,
                Flags = flags,
                EventCounters = PlayerAnimNetState.PackCounters(_jumpCount, _throwCount),
                HandItemId = hand != null ? hand.NetworkObjectId : 0,
            };
        }

        /// <summary>
        /// Item in this player's hand: from the slots on the owner, by NetworkObjectId from the net state elsewhere
        /// (the item syncs its own pose; the body only has to reach for it).
        /// </summary>
        public HeldItemBase ResolveHandItem()
        {
            if (IsOwner) return _heldItems.HandItem;

            ulong id = _netState.Value.HandItemId;
            // Don't cache a miss for a nonzero id: the item may not have spawned here yet.
            if (id == _resolvedItemId && (id == 0 || _resolvedItem != null)) return _resolvedItem;

            _resolvedItemId = id;
            _resolvedItem = null;
            if (id != 0 && NetworkManager != null &&
                NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(id, out NetworkObject networkObject))
                _resolvedItem = networkObject.GetComponent<HeldItemBase>();

            return _resolvedItem;
        }
    }
}
