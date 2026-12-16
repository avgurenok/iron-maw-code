using System;
using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using Cysharp.Threading.Tasks;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    public enum PlayerMoveState { Idle, Walking, Running, Crouching, Exhausted }

    /// <summary>
    /// First-person character controller built on CharacterController. Synced: position
    /// (NetworkTransform), yaw (written by PlayerCameraController), MoveState (NetworkVariable,
    /// for animation). Not synced: camera pitch, headbob, vertical velocity.
    /// </summary>
    // Runs after the train movers (TrainRigidCarFollower -500, TrainBogie -50, TrainCarBody -40) and
    // TrainPassenger(50) so ApplyMove() carries the player with this frame's car pose.
    [RequireComponent(typeof(CharacterController))]
    [DefaultExecutionOrder(100)]
    public partial class PlayerController : NetworkBehaviour, IRuntimable
    {
        [Header("Movement Speeds (m/s)")]
        [SerializeField] private float _walkSpeed = 3.5f;
        [SerializeField] private float _runSpeed = 6.5f;
        [SerializeField] private float _crouchSpeed = 1.8f;
        [SerializeField] private float _exhaustedSpeed = 2.2f;

        [Header("Direction Speed (x forward speed)")]
        [Tooltip("Pure strafe speed while walking (also exhausted). Between forward, side and back the speed follows an ellipse, so the input direction never bends.")]
        [SerializeField, Range(0.3f, 1f)] private float _walkSideMultiplier = 0.9f;
        [Tooltip("Straight-back speed while walking (also exhausted).")]
        [SerializeField, Range(0.3f, 1f)] private float _walkBackMultiplier = 0.8f;
        [Tooltip("Pure strafe speed while running. Only forward has a sprint clip, other directions top out at the jog clips (2.6 m/s); the rest slides.")]
        [SerializeField, Range(0.3f, 1f)] private float _runSideMultiplier = 0.75f;
        [Tooltip("Straight-back speed while running.")]
        [SerializeField, Range(0.3f, 1f)] private float _runBackMultiplier = 0.6f;

        [Header("Movement Feel")]
        [Tooltip("Acceleration (m/s²).")]
        [SerializeField] private float _acceleration = 8f;

        [Tooltip("Deceleration (m/s²).")]
        [SerializeField] private float _deceleration = 12f;

        [Tooltip("Air control: 0 = none, 0.25 = partial.")]
        [SerializeField, Range(0f, 1f)] private float _airControl = 0.25f;

        [Header("Train Dismount")]
        [Tooltip("Damping of inherited train momentum after landing (m/s²).")]
        [SerializeField] private float _landingFriction = 10f;

        [Header("Jump")]
        [SerializeField] private float _jumpHeight = 1.1f;

        [Tooltip("Time after leaving a ledge during which a jump is still allowed (s).")]
        [SerializeField] private float _coyoteTime = 0.15f;

        [Header("Gravity")]
        [SerializeField] private float _gravity = -15f;
        [SerializeField] private float _terminalVelocity = -30f;

        [Header("Ground Detection")]
        [Tooltip("Extra SphereCast distance below the capsule.")]
        [SerializeField] private float _groundCheckOffset = 0.05f;
        [SerializeField] private LayerMask _groundLayers = ~0;

        [Header("Slope")]
        [Tooltip("Slide speed on steep slopes.")]
        [SerializeField] private float _slopeSlideSpeed = 6f;

        [Header("Crouch")]
        [SerializeField] private float _standingHeight = 1.8f;
        [SerializeField] private float _crouchingHeight = 1.0f;
        [SerializeField] private float _crouchTransitionSpeed = 10f;

        [Header("Physics Interaction")]
        [Tooltip("Push force applied to Rigidbodies on contact (horizontal only).")]
        [SerializeField] private float _pushForce = 1.5f;

        private readonly NetworkVariable<PlayerMoveState> _networkMoveState = new(
    PlayerMoveState.Idle, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        /// <summary>Cheat: multiplies every movement speed of the local player (1 = off). Survives restarts.</summary>
        [AutoStaticsCleanup]
        public static float CheatSpeedMultiplier = 1f;

        public PlayerMoveState MoveState { get; private set; }
        public bool IsGrounded { get; private set; }
        public bool IsCrouching => _isCrouching;

        /// <summary>World velocity from the CharacterController.</summary>
        public Vector3 Velocity => _cc.velocity;

        /// <summary>Remaining train momentum after jumping off. Zero on the train and once damped.</summary>
        public Vector3 InheritedVelocity => _inheritedVelocity;

        /// <summary>
        /// Horizontal velocity from the player's own input (world axes), excluding train, inherited
        /// momentum and void pull; drives leg animation. Stale while the CC is off (ladder).
        /// </summary>
        public Vector3 LocomotionVelocity => _horizontalVelocity;

        /// <summary>
        /// True only when the player's own input moves the body this frame. Unlike Velocity, it
        /// ignores train anchor delta and never sticks while the CC is off. Drives headbob and footsteps.
        /// </summary>
        public bool IsBodyMoving { get; private set; }

        /// <summary>Fired the exact frame vertical velocity is set for a real jump takeoff (not on every jump-button press).</summary>
        public event Action OnJumpStart;

        /// <summary>Fired the frame IsGrounded flips false to true. Payload = |vertical speed| at the instant of impact, before the -2f ground clamp.</summary>
        public event Action<float> OnLanded;

        private CharacterController _cc;
        private readonly RaycastHit[] _castHits = new RaycastHit[16];
        private PlayerStamina _stamina;
        private TrainPassenger _trainPassenger;
        private VoidExposureState _voidExposure;

        private Vector3 _horizontalVelocity;
        private float _verticalVelocity;
        private float _coyoteTimer;
        private bool _jumpQueued;
        private const float JumpStallGrace = 0.3f; // s after takeoff before a vertical stall counts as a landing
        private const float JumpStallSpeed = 0.6f; // m/s actual vertical speed below which the body is "not moving"
        private const float JumpStallTime = 0.25f; // s of continuous stall that counts as landed
        private const float JumpMaxAirTime = 4f; // s, safety net
        private float _jumpAirTime;
        private float _jumpStallTime;
        private float _lastY;
        private bool _jumpAirborne; // a stamina-paying jump is in the air; cleared on landing
        private bool _isCrouching;

        // Freezing takes away control, not the transform: gravity and the void still move the body.
        private bool IsFrozenLocked => _frozenState != null && _frozenState.IsMovementLocked;

        /// <summary>Local-only scripted stop (MonsterSightingEvent): walking input and jumps are ignored, the body still obeys physics.</summary>
        public bool LocalMoveLock { get; set; }

        private Vector3 _groundNormal = Vector3.up;
        private bool _onSteepSlope;
        private bool _wasGrounded = true;

        private FrozenPlayerState _frozenState;
        private AdrenalinBoostState _adrenalinBoost;
        private PlayerWarmth _warmth;
        private HeldItemController _heldItems;
        private PlayerHatWearer _hatWearer;
        private PlayerGhost _ghost;
        private PlayerOutfitSync _outfit;

        private bool IsGhost => _ghost != null && _ghost.IsGhost;
        // A spectating ghost's body waits where it was left.
        private bool MoveLocked => LocalMoveLock || (_ghost != null && _ghost.IsSpectating);

        private float _cachedWidthForBagFix;

        private Vector3 _inheritedVelocity;

        private IInputReadService Input => _input.Value;
        private readonly Lazy<IInputReadService> _input =
            new(() => ServiceLocator.Resolve<IInputReadService>());

        private IInputWriteService InputWrite => _inputWrite.Value;
        private readonly Lazy<IInputWriteService> _inputWrite =
            new(() => ServiceLocator.Resolve<IInputWriteService>());

        private readonly Lazy<IRuntimeRegistry> _runtimeRegistry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            if (!IsOwner || !IsLocalPlayer) return;
            _runtimeRegistry.Value.Register(this);
            InputWrite.SetActionMapToPlayer();
            var player = PlayerComponentsContainer.Of(this);
            _cc = player.CharacterController;
            _stamina = player.Stamina;
            _trainPassenger = player.TrainPassenger;
            _voidExposure = player.VoidExposure;
            _frozenState = player.FrozenState;
            _adrenalinBoost = player.AdrenalinBoost;
            _warmth = player.Warmth;
            _heldItems = player.HeldItems;
            _hatWearer = player.HatWearer;
            _ghost = player.Ghost;
            _outfit = player.Outfit;

            _cc.height = _standingHeight;
            _cc.center = Vector3.up * (_standingHeight * 0.5f);

            Input.OnPlayerJump += QueueJump;
            Input.OnPlayerCrouch += ToggleCrouch;
            _stamina.OnExhausted += HandleExhausted;
            _stamina.OnRecovered += HandleRecovered;
            if (player.CameraController != null)
            {
                _stamina.CreateHud(player.CameraController.Camera);
                player.Health.CreateHud(player.CameraController.Camera);
                _heldItems.CreateHud(player.CameraController.Camera, _hatWearer);
            }
            _trainPassenger.OnDisembarked += InheritTrainVelocity;

            //_cachedWidthForBagFix = _cc.skinWidth;

            //_cc.skinWidth = 0.00001f;
            //ReturnWidth().Forget(); // bug fix do not remove this
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            if (!IsOwner || !IsLocalPlayer) return;
            _runtimeRegistry.Value.Unregister(this);
            InputWrite.SetActionMapToUI();
            Input.OnPlayerJump -= QueueJump;
            Input.OnPlayerCrouch -= ToggleCrouch;
            _stamina.OnExhausted -= HandleExhausted;
            _stamina.OnRecovered -= HandleRecovered;
            _stamina.DestroyHud();
            PlayerComponentsContainer.Of(this).Health.DestroyHud();
            _heldItems.DestroyHud();
            _trainPassenger.OnDisembarked -= InheritTrainVelocity;
        }

        private void Update()
        {
            if (!IsOwner || !IsLocalPlayer) return;

            // CC is off during a climb; LadderClimbController owns transform.position.
            if (!_cc.enabled)
            {
                IsBodyMoving = false; // don't let this stick to whatever it was before the climb
                return;
            }

            CheckGround();
            TickCoyoteTime();
            TickState();
            TickVertical();
            TickHorizontal();
            TickInheritedVelocity();
            ApplyMove();
            SmoothCrouch();

            if (_networkMoveState.Value != MoveState)
                _networkMoveState.Value = MoveState;
        }

        // SphereCast is more reliable than cc.isGrounded, which flickers on ledge edges;
        // cc.isGrounded is the fallback for very narrow geometry.
        private void CheckGround()
        {
            Vector3 origin = transform.position + Vector3.up * _cc.radius;
            float castDist = _cc.radius + _groundCheckOffset;

            IsGrounded = SphereCastSolid(origin, _cc.radius - 0.01f, Vector3.down, castDist, out RaycastHit hit);

            if (IsGrounded)
            {
                _groundNormal = hit.normal;
                _onSteepSlope = Vector3.Angle(Vector3.up, _groundNormal) > _cc.slopeLimit;
            }
            else
            {
                IsGrounded = _cc.isGrounded;
                _groundNormal = Vector3.up;
                _onSteepSlope = false;
            }

            // Fires before TickVertical() clamps _verticalVelocity, so this is the real impact speed.
            if (IsGrounded && !_wasGrounded)
                OnLanded?.Invoke(Mathf.Abs(_verticalVelocity));

            _wasGrounded = IsGrounded;
        }

        private void TickCoyoteTime()
        {
            if (IsGrounded) _coyoteTimer = _coyoteTime;
            else _coyoteTimer -= Time.deltaTime;
        }

        // State changes only on the ground; the last one is kept in the air.
        private void TickState()
        {
            if (!IsGrounded) return;

            bool hasInput = !MoveLocked && Input.PlayerMoveValue.sqrMagnitude > 0.01f;

            // A ghost has no stamina: it runs as long as it likes and never tires.
            if (IsGhost)
            {
                MoveState = _isCrouching ? PlayerMoveState.Crouching
                    : !hasInput ? PlayerMoveState.Idle
                    : Input.IsPlayerRunning ? PlayerMoveState.Running : PlayerMoveState.Walking;
                return;
            }

            bool canRun = Input.IsPlayerRunning && !_isCrouching && !_stamina.IsExhausted;

            if (_isCrouching)
            {
                MoveState = PlayerMoveState.Crouching;
                _stamina.RecoverAtRest(Time.deltaTime);
                return;
            }

            switch (MoveState)
            {
                case PlayerMoveState.Exhausted:
                    // Running is blocked; exit via OnRecovered.
                    if (hasInput) _stamina.RecoverWhileMoving(Time.deltaTime);
                    else _stamina.RecoverAtRest(Time.deltaTime);
                    break;

                case PlayerMoveState.Running:
                    if (canRun && hasInput)
                    {
                        _stamina.Drain(Time.deltaTime);
                    }
                    else
                    {
                        MoveState = hasInput ? PlayerMoveState.Walking : PlayerMoveState.Idle;
                        if (hasInput) _stamina.RecoverWhileMoving(Time.deltaTime);
                        else _stamina.RecoverAtRest(Time.deltaTime);
                    }
                    break;

                default:
                    if (canRun && hasInput)
                    {
                        MoveState = PlayerMoveState.Running;
                        _stamina.Drain(Time.deltaTime);
                    }
                    else if (hasInput)
                    {
                        MoveState = PlayerMoveState.Walking;
                        _stamina.RecoverWhileMoving(Time.deltaTime);
                    }
                    else
                    {
                        MoveState = PlayerMoveState.Idle;
                        _stamina.RecoverAtRest(Time.deltaTime);
                    }
                    break;
            }
        }

        // Landing of a stamina-paying jump. Three exits so the recovery lock can never stick on awkward geometry:
        // 1) grounded with no upward speed (also on a steep slope); 2) the body actually stopped moving vertically
        // (wedged on furniture or a ledge where the ground cast misses); 3) a hard airtime cap.
        private void TickJumpLanding()
        {
            float dt = Time.deltaTime;
            float y = transform.position.y;
            float actualVy = dt > 0f ? (y - _lastY) / dt : 0f;
            _lastY = y;
            if (!_jumpAirborne) return;

            _jumpAirTime += dt;
            bool landed = IsGrounded && _verticalVelocity <= 0f;

            // Skip the takeoff and apex: the real speed is near zero there for a moment.
            if (_jumpAirTime > JumpStallGrace && Mathf.Abs(actualVy) < JumpStallSpeed) _jumpStallTime += dt;
            else _jumpStallTime = 0f;
            if (_jumpStallTime >= JumpStallTime || _jumpAirTime >= JumpMaxAirTime) landed = true;

            if (!landed) return;
            _jumpAirborne = false;
            _stamina.NotifyJumpLanded();
        }

        // Grounded velocity is clamped to -2 so accumulated gravity cannot punch through the floor.
        private void TickVertical()
        {
            TickJumpLanding();

            if (IsGrounded && !_onSteepSlope)
            {
                // Always press down, not just cap the fall: the ground cast reaches ~0.4 m below the feet,
                // so a body placed above the floor at zero speed counted as grounded and hovered forever.
                // Upward speed is kept: the cast still sees the ground for the first frames of a jump.
                if (_verticalVelocity <= 0f) _verticalVelocity = -2f;

                // Exhausted players cannot jump (a ghost has no stamina).
                if (_jumpQueued && _coyoteTimer > 0f && (IsGhost || !_stamina.IsExhausted))
                {
                    float jumpHeight = IsGhost ? _jumpHeight * _ghost.JumpHeightMultiplier : _jumpHeight;
                    _verticalVelocity = Mathf.Sqrt(-2f * _gravity * jumpHeight);
                    _coyoteTimer = 0f;
                    if (!IsGhost)
                    {
                        _stamina.DrainJump();
                        _jumpAirborne = true;
                        _jumpAirTime = 0f;
                        _jumpStallTime = 0f;
                    }
                    OnJumpStart?.Invoke();
                    if (IsOwner) CameraShake.Local(CameraShake.Strength.Light, 0.25f);
                }
            }
            else
            {
                _verticalVelocity = Mathf.Max(
                    _verticalVelocity + _gravity * Time.deltaTime,
                    _terminalVelocity
                );
            }

            _jumpQueued = false;
        }

        // MoveTowards gives linear convergence: predictable acceleration, turns require slowing down.
        private void TickHorizontal()
        {
            Vector2 raw = MoveLocked ? Vector2.zero : Input.PlayerMoveValue;
            bool hasInput = raw.sqrMagnitude > 0.01f;

            float freezeMultiplier = _frozenState != null ? _frozenState.SpeedMultiplier : 1f;
            if (_warmth != null) freezeMultiplier *= _warmth.SpeedMultiplier; // numb legs + hunter stun
            HeldItemBase hand = _heldItems != null ? _heldItems.HandItem : null;
            if (hand != null) // stacks with heat loss; Executive boots shrink the penalty
                freezeMultiplier *= ItemWeightRules.Instance.SpeedMultiplier(hand, _outfit != null ? _outfit.Perks.HeavyCarryPenaltyScale : 1f);
            float boostMultiplier = _adrenalinBoost != null ? _adrenalinBoost.SpeedMultiplier : 1f;
            if (IsGhost)
            {
                // Weightless and numb to the cold: only the ghost's own pace counts (load costs its grip instead).
                freezeMultiplier = 1f;
                boostMultiplier = _ghost.SpeedMultiplier;
            }

            // Stops headbob mid-ramp so the camera does not keep "walking" while the body freezes.
            IsBodyMoving = hasInput && freezeMultiplier > 0.35f;

            float targetSpeed = GetTargetSpeed();
            if (hasInput && !IsGhost) targetSpeed *= DirectionMultiplier(raw);
            Vector3 inputDirection = (transform.right * raw.x + transform.forward * raw.y).normalized;

            Vector3 targetVelocity = hasInput
                ? inputDirection * (targetSpeed * freezeMultiplier * boostMultiplier * CheatSpeedMultiplier)
                : Vector3.zero;

            float currentSpeed = _horizontalVelocity.magnitude;
            float ghostPace = IsGhost ? _ghost.SpeedMultiplier : 1f;
            bool accelerating = hasInput && currentSpeed < targetSpeed * CheatSpeedMultiplier * ghostPace;
            // A ghost's capsule also starts and stops harder, and steers fully in the air.
            float response = IsGhost ? _ghost.AccelerationMultiplier : 1f;
            float rate = (accelerating ? _acceleration : _deceleration) * Mathf.Max(1f, CheatSpeedMultiplier) * ghostPace * response;
            float controlFactor = IsGrounded || IsGhost ? 1f : _airControl;

            _horizontalVelocity = Vector3.MoveTowards(
                _horizontalVelocity,
                targetVelocity,
                rate * controlFactor * Time.deltaTime
            );
        }

        /// <summary>
        /// Speed factor for the local input direction: 1 forward, side/back multipliers at 90/180 deg, an ellipse between
        /// (front half: forward-side, back half: back-side). Crouch is exempt: its clips cover every direction.
        /// </summary>
        private float DirectionMultiplier(Vector2 raw)
        {
            float side, back;
            switch (MoveState)
            {
                case PlayerMoveState.Running: side = _runSideMultiplier; back = _runBackMultiplier; break;
                case PlayerMoveState.Crouching: return 1f;
                default: side = _walkSideMultiplier; back = _walkBackMultiplier; break;
            }
            Vector2 d = raw.normalized;
            float along = d.y >= 0f ? d.y : d.y / back;
            float across = d.x / side;
            return 1f / Mathf.Sqrt(along * along + across * across);
        }

        // State only updates on the ground, so a standing jump leaves Idle (speed 0) in the air: air steering falls back to walk pace.
        private float GetTargetSpeed() => MoveState switch
        {
            PlayerMoveState.Idle when !IsGrounded => _walkSpeed * (_hatWearer != null ? _hatWearer.Perks.WalkSpeedMultiplier : 1f),
            PlayerMoveState.Walking => _walkSpeed * (_hatWearer != null ? _hatWearer.Perks.WalkSpeedMultiplier : 1f),
            PlayerMoveState.Running => _runSpeed,
            PlayerMoveState.Crouching => _crouchSpeed,
            PlayerMoveState.Exhausted => _exhaustedSpeed,
            _ => 0f
        };

        private void ApplyMove()
        {
            Vector3 move = _horizontalVelocity + Vector3.up * _verticalVelocity;

            if (_onSteepSlope)
            {
                Vector3 slideDir = Vector3.ProjectOnPlane(Vector3.down, _groundNormal).normalized;
                move += slideDir * _slopeSlideSpeed;
            }

            Vector3 totalMove = move * Time.deltaTime;

            if (_trainPassenger != null && _trainPassenger.CurrentAnchor != null)
            {
                // Own motion turns with the car like the view does, or momentum would drift sideways in curves.
                Quaternion carYaw = Quaternion.Euler(0f, CarryWithTrain(), 0f);
                totalMove = carYaw * totalMove;
                _horizontalVelocity = carYaw * _horizontalVelocity;

                // On the train the anchor delta is the motion; reboarding mid-damping would double it.
                _inheritedVelocity = Vector3.zero;
            }
            else if (_inheritedVelocity != Vector3.zero)
            {
                totalMove += _inheritedVelocity * Time.deltaTime;
            }

            // Already an integrated velocity; scale by deltaTime once. Same single-Move() rule as above.
            if (_voidExposure != null)
            {
                totalMove += _voidExposure.AccumulatedVelocity * Time.deltaTime;
            }

            _cc.Move(totalMove);
        }

        /// <summary>
        /// Moves the body rigidly with the car, then collides only the player's own motion against it.
        /// autoSyncTransforms is off and the train moves its transform in Update, so PhysX holds the car
        /// up to a fixed step behind (40 cm at 20 m/s). Sweeping the anchor delta through those stale
        /// colliders let the player sink into a wall or rail the car was moving toward, and the next
        /// sync shoved them out on either side: shaking at low speed, falling through at high speed.
        /// A rigid carry keeps the car-relative position, so it can't penetrate the car itself.
        /// Returns the car's heading change in degrees (the view has already turned by it).
        /// </summary>
        private float CarryWithTrain()
        {
            transform.position += _trainPassenger.ConsumeAnchorDelta(out float yawDegrees);

            // Syncs the car colliders AND this CC (it ignores a raw transform write until synced).
            Physics.SyncTransforms();
            return yawDegrees;
        }

        // Shift the capsule by half the height delta so its bottom stays put and never sinks into the floor.
        private void SmoothCrouch()
        {
            float targetHeight = _isCrouching ? _crouchingHeight : _standingHeight;
            if (Mathf.Abs(_cc.height - targetHeight) < 0.001f) return;

            float prev = _cc.height;
            float next = Mathf.Lerp(prev, targetHeight, _crouchTransitionSpeed * Time.deltaTime);

            _cc.height = next;
            _cc.center = Vector3.up * (next * 0.5f);

            _cc.Move(Vector3.up * ((next - prev) * 0.5f));
        }

        private bool CanStandUp()
        {
            Vector3 origin = transform.position + Vector3.up * _crouchingHeight;
            float checkDist = _standingHeight - _crouchingHeight - 0.05f;

            return !SphereCastSolid(origin, _cc.radius - 0.01f, Vector3.up, checkDist, out _);
        }

        /// <summary>
        /// Physics.SphereCast on _groundLayers that skips colliders the controller ignores (Physics.IgnoreCollision,
        /// e.g. snow and ice over an altar well), so the ground check agrees with what the capsule really touches.
        /// Like SphereCast, colliders already overlapping at the start are not hits.
        /// </summary>
        private bool SphereCastSolid(Vector3 origin, float radius, Vector3 direction, float distance, out RaycastHit nearest)
        {
            nearest = default;
            bool found = false;
            int count = Physics.SphereCastNonAlloc(origin, radius, direction, _castHits, distance, _groundLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = _castHits[i];
                if (hit.distance <= 0f || hit.collider == _cc || Physics.GetIgnoreCollision(_cc, hit.collider)) continue;
                if (found && hit.distance >= nearest.distance) continue;
                nearest = hit;
                found = true;
            }
            return found;
        }

        private void QueueJump()
        {
            if (IsFrozenLocked || MoveLocked) return;
            if (_isCrouching) { TryStandUp(); return; }
            _jumpQueued = true;
        }

        private void ToggleCrouch()
        {
            // CC off: someone else owns the body (ladder, device, harpoon drag).
            if (IsFrozenLocked || MoveLocked || !_cc.enabled) return;
            if (_isCrouching) TryStandUp();
            else _isCrouching = true;
            CameraShake.Local(CameraShake.Strength.Tiny, 0.25f);
        }

        private void TryStandUp()
        {
            if (CanStandUp()) _isCrouching = false;
        }

        private void HandleExhausted() => MoveState = PlayerMoveState.Exhausted;

        private void HandleRecovered()
        {
            // TickState() picks the correct state next frame.
            if (MoveState == PlayerMoveState.Exhausted)
                MoveState = PlayerMoveState.Idle;
        }

        /// <summary>
        /// Flushes accumulated gravity and momentum. Call after re-enabling the CC (e.g. after a climb).
        /// </summary>
        public void ResetVelocities()
        {
            _horizontalVelocity = Vector3.zero;
            _verticalVelocity = 0f;
            _jumpQueued = false;
            _coyoteTimer = 0f;
            _wasGrounded = true; // avoid a phantom OnLanded firing off stale fall speed right after a climb
            _inheritedVelocity = Vector3.zero;
        }

        // Horizontal push only: a vertical component pushes objects through the floor.
        private void OnControllerColliderHit(ControllerColliderHit hit)
        {
            Rigidbody rb = hit.collider.attachedRigidbody;
            if (rb == null || rb.isKinematic) return;
            if (hit.moveDirection.y < -0.3f) return;

            Vector3 pushDir = new(hit.moveDirection.x, 0f, hit.moveDirection.z);
            rb.AddForce(pushDir * _pushForce, ForceMode.Force);
        }

        private async UniTaskVoid ReturnWidth()
        {
            await UniTask.Delay(TimeSpan.FromSeconds(1f), cancellationToken: this.GetCancellationTokenOnDestroy());
            _cc.skinWidth = _cachedWidthForBagFix;
        }

        /// <summary>
        /// Jumped off a moving train: the body keeps the train's velocity. Vertical is dropped and left
        /// to gravity, otherwise grades would launch the player or slam them into the ground.
        /// </summary>
        private void InheritTrainVelocity(Vector3 trainVelocity)
        {
            trainVelocity.y = 0f;
            _inheritedVelocity = trainVelocity;
        }

        /// <summary>
        /// Momentum is not damped in the air (that makes jumping off scary); damping starts on landing.
        /// MoveTowards, not Lerp, so the slowdown is linear and predictable.
        /// </summary>
        private void TickInheritedVelocity()
        {
            if (!IsGrounded || _inheritedVelocity == Vector3.zero) return;

            _inheritedVelocity = Vector3.MoveTowards(
                _inheritedVelocity, Vector3.zero, _landingFriction * Time.deltaTime);
        }
    }
}