using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Local player camera: mouse look, crouch height, headbob, FOV. Local only; just yaw is
    /// synced, via transform.rotation picked up by NetworkTransform.
    /// </summary>
    [DefaultExecutionOrder(-2000)]
    public class PlayerCameraController : NetworkBehaviour, IRuntimable
    {
        [Header("References")]
        [Tooltip("Empty child at eye level. Rotates on X (pitch); the camera is its child.")]
        [SerializeField, RequiredValue] private Transform _cameraRoot;
        [SerializeField, RequiredValue] private Camera _camera;
        [SerializeField, RequiredValue] private AudioListener _audioListener;
        [Tooltip("Single summing point for camera FX (VoidDreadCameraFX, Adrenalin, future sources).")]
        [SerializeField, RequiredValue] private CameraEffectsCompositor _effectsCompositor;

        [Header("Look")]
        [SerializeField] private float _pitchMin = -85f;
        [Tooltip("Lowest look-down pitch (deg, positive is down). 75: the own first-person body hides everything under the eye, the view never reaches behind the heels.")]
        [SerializeField] private float _pitchMax = 75f;

        [Header("Look-down eye drop (the head nods toward the chest)")]
        [Tooltip("Looking down lowers the eye this far (m) at the end pitch; the first-person body stays put, so the chest comes closer.")]
        [SerializeField, Min(0f)] private float _lookDownEyeDrop = 0.06f;
        [Tooltip("Looking down moves the eye this far forward (m) at the end pitch (the head pivots on the neck). 0 = drop only.")]
        [SerializeField] private float _lookDownEyeForward;
        [Tooltip("Look-down pitch (deg) where the eye starts to drop.")]
        [SerializeField, Range(0f, 90f)] private float _lookDownEyeStart = 20f;
        [Tooltip("Look-down pitch (deg) where the drop is complete.")]
        [SerializeField, Range(0f, 90f)] private float _lookDownEyeEnd = 75f;

        [Header("FOV (horizontal deg at 16:9, see CameraFov)")]
        [SerializeField, Range(60f, 120f)] private float _walkFOV = 95f;
        [SerializeField, Range(60f, 120f)] private float _runFOV = 103f;
        [SerializeField, Range(60f, 120f)] private float _crouchFOV = 91f;
        [SerializeField, Range(60f, 120f)] private float _exhaustedFOV = 92f;
        [SerializeField] private float _fovSpeed = 5f;

        [Header("Camera Height")]
        [SerializeField] private float _standingCameraY = 1.6f;
        [SerializeField] private float _crouchingCameraY = 0.8f;
        [SerializeField] private float _cameraHeightSpeed = 10f;

        [Tooltip("Multiplies every profile's VerticalAmplitude; the bob swings +-amplitude around the eye height.")]
        [SerializeField, Range(0f, 1f)] private float _bobVerticalScale = 0.4f;

        [Header("Headbob Profiles")]
        [SerializeField] private HeadbobProfile _walkBob = HeadbobProfile.Walk();
        [SerializeField] private HeadbobProfile _runBob = HeadbobProfile.Run();
        [SerializeField] private HeadbobProfile _crouchBob = HeadbobProfile.Crouch();
        [SerializeField] private HeadbobProfile _exhaustedBob = HeadbobProfile.Exhausted();

        public Camera Camera => _camera;

        /// <summary>Eye-level pivot (pitch). Exists on remote copies too: a spectator reads poses relative to the root.</summary>
        public Transform CameraRoot => _cameraRoot;

        /// <summary>
        /// Owner: the view is driven from outside (a ghost watching another contributor, see GhostSpectator). Look, headbob,
        /// height and FOV pause; yaw and pitch keep their values, so the own view comes back exactly as it was left.
        /// </summary>
        public bool ExternallyDriven { get; set; }

        /// <summary>Look pitch in degrees, positive is down. Owner only; remote players get it via PlayerAnimationSync.</summary>
        public float Pitch => _pitch;

        /// <summary>Look-down eye drop knobs (cheat fpbody.eye): drop and forward (m) at the end pitch, the pitch range (deg).</summary>
        public float LookDownEyeDrop { get => _lookDownEyeDrop; set => _lookDownEyeDrop = value; }
        public float LookDownEyeForward { get => _lookDownEyeForward; set => _lookDownEyeForward = value; }
        public float LookDownEyeStart { get => _lookDownEyeStart; set => _lookDownEyeStart = value; }
        public float LookDownEyeEnd { get => _lookDownEyeEnd; set => _lookDownEyeEnd = value; }

        /// <summary>
        /// The look-down nod currently in CameraRoot.localPosition (parent axes). The first-person body subtracts it: the
        /// body stays where the undropped eye would put it.
        /// </summary>
        public Vector3 LookDownEyeOffset { get; private set; }

        /// <summary>
        /// This player's listener. Audio systems find it via IRuntimeRegistry, where only the local
        /// owner registers; FindAnyObjectByType would scan tens of thousands of objects and may
        /// return the disabled loading-screen listener.
        /// </summary>
        public AudioListener AudioListener => _audioListener;

        /// <summary>
        /// Fired every time the bob wave crosses a step peak — one call per footstep,
        /// including on ladder rungs (one-shot impulse). PlayerFootstepAudio subscribes
        /// to this instead of running its own timer, so SFX always matches what the
        /// camera visually does. Surface/train detection stays FootstepAudio's job.
        /// </summary>
        public event Action OnBobStep;

        /// <summary>
        /// Foot of the last OnBobStep while the legs drive the bob: -1 = unknown (timer fallback, ladder rung),
        /// 0 = left (plant at whole gait cycles), 1 = right (half cycles). Footprints use it to pick the ankle.
        /// </summary>
        public int LastStepFoot { get; private set; } = -1;
        private bool _gaitDrivesBob;

        /// <summary>
        /// Look locked onto a point (hunter lunge): mouse input is ignored and the camera snaps to
        /// keep the target centered. Null means free look.
        /// </summary>
        public Transform LookLockTarget { get; set; }

        /// <summary>
        /// Camera taken off the head (operating a device, see ICameraViewOverride). Null means the normal first-person
        /// view. Look, headbob and height pause; FOV and camera FX keep running.
        /// </summary>
        public ICameraViewOverride ViewOverride { get; set; }

        [Header("Look lock")]
        [Tooltip("Turn speed toward LookLockTarget, degrees/s. High values snap the head in a fraction of a second.")]
        [SerializeField] private float _lookLockDegreesPerSecond = 900f;
        [Tooltip("Exponential catch-up toward LookLockTarget, 1/s: 18 closes ~26% of a 180° gap per 60 fps frame.")]
        [SerializeField, Min(0f)] private float _lookLockSharpness = 18f;

        [Header("Death view")]
        [Tooltip("Short third-person look at the own corpse after death (PlayerDeathCamera).")]
        [SerializeField] private DeathViewSettings _deathView = new();

        [Header("Focus dot")]
        [Tooltip("Faint center dot (FocusDot) that steadies the eye. Alpha 0 hides it.")]
        [SerializeField] private Color _focusDotColor = new(0.7f, 0.7f, 0.7f, 0.18f);
        [Tooltip("Side in render-texture pixels. Even values stay centered.")]
        [SerializeField, Min(1)] private int _focusDotSize = 2;

        private PlayerController _player;
        private FocusDot _focusDot;

        private float _pitch;
        private float _yaw;
        private float _currentCameraY;
        private float _bobTimer;
        private Vector3 _bobOffset;
        private PlayerComponentsContainer _components;
        private int _gaitStateHash;
        private float _gaitCycles;

        // One-shot impulse (ladder rungs) — decays independently of the continuous bob wave.
        private float _impulseTimer;
        private float _impulseAmplitude;
        private const float ImpulseDuration = 0.22f;

        private LadderClimbController _ladderController;
        private DraggableController _draggableController;
        private FrozenPlayerState _frozenState;
        private VoidExposureState _voidExposure;

        private IInputReadService Input => _input.Value;
        private readonly Lazy<IInputReadService> _input =
            new(() => ServiceLocator.Resolve<IInputReadService>());

        private readonly Lazy<IRuntimeRegistry> _runtimeRegistry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        // Loading screen gate: avoids two active cameras at once.
        private IDisposable _loadingScreenSubscription;
        private ILoadingScreenService _pendingLoadingScreen;
        private Action _pendingCameraClearanceHandler;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            // Non-owned cameras stay off, full stop — no loading-screen coordination needed for them.
            _camera.enabled = false;
            _audioListener.enabled = false;
            if (!IsOwner || !IsLocalPlayer)
            {
                MainCameraTag.Deny(_camera);
                return;
            }

            // Siblings live in [Interaction]/[Status], not above CameraRoot — resolve via the hub.
            var player = PlayerComponentsContainer.Of(this);
            _components = player;
            _player = player.PlayerController;
            _ladderController = player.LadderClimb;
            _draggableController = player.DraggableController;

            _frozenState = player.FrozenState;

            _currentCameraY = _standingCameraY;

            // Initialize from the current transform so prefab placement is respected.
            _yaw = _player.transform.eulerAngles.y;
            _pitch = _cameraRoot.localEulerAngles.x;
            if (_pitch > 180f) _pitch -= 360f;

            _loadingScreenSubscription = _runtimeRegistry.Value.Subscribe<LoadingScreenController>(
                service => WaitForCameraClearance(service),
                service => { });

            _runtimeRegistry.Value.Register(this);

            if (_focusDotColor.a > 0f)
                _focusDot = FocusDot.Create(_camera, _focusDotColor, _focusDotSize);
        }

        // Only one camera may be active: wait for the loading screen to tear down its own
        // camera (OnGameCameraActivationAllowed) before turning ours on.
        // Guards against RuntimeRegistry.Subscribe replaying onAdd more than once.
        private void WaitForCameraClearance(ILoadingScreenService loadingScreen)
        {
            DetachPendingClearanceHandler();

            if (!loadingScreen.IsIntroPlaying)
            {
                ActivateLocalCamera();
                return;
            }

            _pendingLoadingScreen = loadingScreen;
            _pendingCameraClearanceHandler = OnAllowed;
            loadingScreen.OnGameCameraActivationAllowed += _pendingCameraClearanceHandler;

            void OnAllowed()
            {
                DetachPendingClearanceHandler();
                ActivateLocalCamera();
            }
        }

        private void DetachPendingClearanceHandler()
        {
            if (_pendingLoadingScreen != null && _pendingCameraClearanceHandler != null)
                _pendingLoadingScreen.OnGameCameraActivationAllowed -= _pendingCameraClearanceHandler;

            _pendingLoadingScreen = null;
            _pendingCameraClearanceHandler = null;
        }

        private void ActivateLocalCamera()
        {
            if (!IsOwner || !IsLocalPlayer) return;
            _camera.enabled = true;
            _audioListener.enabled = true;

            // Tagged here, not in the prefab: every player instantiates it, which would make
            // Camera.main nondeterministic on the host. Claim also untags the menu/loading camera.
            MainCameraTag.Claim(_camera);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _loadingScreenSubscription?.Dispose();
            _loadingScreenSubscription = null;
            DetachPendingClearanceHandler();
            MainCameraTag.Release(_camera);
            _runtimeRegistry.Value.Unregister(this);
            PlayerDeathCamera.StopFor(_camera);
            if (_focusDot != null) Destroy(_focusDot.gameObject);
        }

        public override void OnDestroy()
        {
            PlayerDeathCamera.StopFor(_camera);
            base.OnDestroy();
        }

        /// <summary>
        /// Owner: shows the own corpse from a short-lived third-person camera. Returns false (nothing shown) when the
        /// player camera isn't live yet, e.g. under the loading screen.
        /// </summary>
        public bool Owner_PlayDeathView(out float seconds)
        {
            seconds = _deathView.Lifetime;
            if (!IsOwner || !IsLocalPlayer || _player == null) return false;
            Vector3 center = _player.transform.position + Vector3.up * _deathView.FallbackCenterHeight;
            return PlayerDeathCamera.Play(_camera, _audioListener, OwnerClientId, center, _camera.transform.forward, _deathView);
        }

        /// <summary>How long the death view shows the corpse (PlayerGhost returns after it).</summary>
        public float DeathViewSeconds => _deathView.Lifetime;

        /// <summary>Owner: ends the death view early (revive).</summary>
        public void Owner_StopDeathView() => PlayerDeathCamera.StopFor(_camera);

        /// <summary>
        /// Turns the view and body with the car the player rides (TrainPassenger), so curves are not felt on the
        /// camera. Body rotation is written now too: Look() can skip a frame (dragging) and would snap later.
        /// </summary>
        public void AddCarriedYaw(float degrees)
        {
            if (!IsOwner || !IsLocalPlayer || _player == null) return;
            _yaw += degrees;
            if (_ladderController != null) _ladderController.ShiftYawFrame(degrees);
            _player.transform.rotation = Quaternion.Euler(0f, _yaw, 0f);
        }

        /// <summary>Owner: places the eye pivot at a world pose and sets the horizontal FOV (while ExternallyDriven).</summary>
        public void Owner_ApplyExternalView(Vector3 position, Quaternion rotation, float horizontalFov)
        {
            _cameraRoot.SetPositionAndRotation(position, rotation);
            _camera.fieldOfView = CameraFov.ToCameraVertical(_camera, horizontalFov);
        }

        /// <summary>Current horizontal FOV in degrees (what a spectator copies).</summary>
        public float HorizontalFov => CameraFov.CurrentHorizontal(_camera);

        /// <summary>Turns body and view level toward a world point (respawn: look at the entry gate). Owner only.</summary>
        public void Owner_FaceTowards(Vector3 worldPoint)
        {
            if (!IsOwner || !IsLocalPlayer || _player == null) return;
            Vector3 flat = worldPoint - _player.transform.position;
            flat.y = 0f;
            if (flat.sqrMagnitude < 0.01f) return;
            _yaw = Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg;
            _pitch = 0f;
            _player.transform.rotation = Quaternion.Euler(0f, _yaw, 0f);
        }

        /// <summary>
        /// Owner: turns body and view exactly onto a world point (yaw and pitch, measured from the eye pivot).
        /// False when the view is not free (ladder, dragging, look lock, external view, too close); pitch beyond
        /// the look limits is clamped and reported through <paramref name="clamped"/>.
        /// </summary>
        public bool Owner_AimAt(Vector3 worldPoint, out bool clamped, out string refusal)
        {
            clamped = false;
            refusal = null;
            if (!IsOwner || !IsLocalPlayer || _player == null) refusal = "not the local player's camera.";
            else if (ExternallyDriven || ViewOverride != null) refusal = "the view is driven externally (ghost / death / device).";
            else if (LookLockTarget != null) refusal = "look is locked onto a target.";
            else if (_ladderController != null && _ladderController.IsClimbing) refusal = "player is on a ladder.";
            else if (_draggableController != null && _draggableController.IsHolding) refusal = "player is dragging an object.";
            if (refusal != null) return false;

            Vector3 to = worldPoint - _cameraRoot.position;
            if (to.sqrMagnitude < 0.0001f)
            {
                refusal = "target is at the eye position.";
                return false;
            }

            float flat = new Vector2(to.x, to.z).magnitude;
            float targetPitch = -Mathf.Atan2(to.y, flat) * Mathf.Rad2Deg;
            _pitch = Mathf.Clamp(targetPitch, _pitchMin, _pitchMax);
            clamped = !Mathf.Approximately(_pitch, targetPitch);
            // Straight up/down: yaw is undefined, keep the current one.
            if (flat > 0.0001f) _yaw = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;

            _player.transform.rotation = Quaternion.Euler(0f, _yaw, 0f);
            _cameraRoot.localRotation = Quaternion.Euler(_pitch, 0f, _effectsCompositor.CombinedLeanRollDegrees());
            return true;
        }

        // LateUpdate: runs after PlayerController has moved the body.
        private void LateUpdate()
        {
            if (!IsOwner || !IsLocalPlayer) return;
            if (ExternallyDriven) return;

            if (ViewOverride != null && ViewOverride.TryGetView(out Pose view, out float viewPitch, out float fovDelta))
            {
                ApplyViewOverride(view, viewPitch);
                TickFOV(fovDelta, ignoreMoveState: true);
                return;
            }

            Look();
            TickFOV();
            TickCameraHeight();
            TickHeadbob();
            ApplyCameraPosition();
        }

        /// <summary>
        /// Places CameraRoot at the override pose and keeps yaw/pitch in step with it, so free look resumes where the
        /// override left off. Headbob is reset: a stale bob offset would pop in on release.
        /// </summary>
        private void ApplyViewOverride(Pose view, float viewPitch)
        {
            _yaw = _player.transform.eulerAngles.y;
            _pitch = Mathf.Clamp(viewPitch, _pitchMin, _pitchMax);
            _bobTimer = 0f;
            _bobOffset = Vector3.zero;
            LookDownEyeOffset = Vector3.zero;

            float leanRoll = _effectsCompositor.CombinedLeanRollDegrees();
            Vector3 shake = _effectsCompositor.CombinedShakeOffset();
            Quaternion rotation = view.rotation * Quaternion.Euler(0f, 0f, leanRoll);
            _cameraRoot.SetPositionAndRotation(view.position + rotation * shake, rotation);
        }

        // Sole writer of _yaw and _pitch; ladder constraints are read from LadderClimbController
        // in the same LateUpdate, so there are no cross-Update timing issues.
        private void Look()
        {
            if (_draggableController != null && _draggableController.IsHolding)
            {
                // Camera stays frozen; forward the delta to DraggableController.LateUpdate.
                _draggableController.CurrentDeltaY = Input.PlayerLookValue.y;
                return;
            }

            if (LookLockTarget != null)
            {
                LookAtLockTarget();
                return;
            }

            float lookMult = _frozenState != null ? _frozenState.LookMultiplier : 1f;
            Vector2 delta = Input.PlayerLookValue * lookMult;

            bool onLadder = _ladderController != null && _ladderController.IsClimbing;
            bool returning = _ladderController != null && _ladderController.IsReturningYaw;
            bool aligning = _ladderController != null && _ladderController.IsAligningPitch;

            _yaw += delta.x;

            if (onLadder)
            {
                // Clamp yaw to ±N degrees around the ladder's facing direction.
                float baseYaw = _ladderController.LadderBaseYaw;
                float yawDelta = Mathf.DeltaAngle(_yaw, baseYaw);
                float limit = _ladderController.YawConstraintDeg;

                if (Mathf.Abs(yawDelta) > limit)
                    _yaw = baseYaw - Mathf.Clamp(yawDelta, -limit, limit);
            }
            else if (returning)
            {
                // Smoothly return yaw to ladder forward after top exit.
                float t = _ladderController.YawReturnProgress;
                float smoothT = t * t * (3f - 2f * t); // smoothstep
                _yaw = Mathf.LerpAngle(_ladderController.YawReturnFrom,
                    _ladderController.LadderBaseYaw, smoothT);
            }

            float pitchMin = onLadder ? _ladderController.PitchMin : _pitchMin;
            float pitchMax = onLadder ? _ladderController.PitchMax : _pitchMax;

            _pitch = Mathf.Clamp(_pitch - delta.y, pitchMin, pitchMax);

            if (aligning)
            {
                // Writing back into _pitch prevents a snap when alignment ends.
                _pitch = Mathf.LerpAngle(_pitch, _ladderController.PitchAlignTarget,
                    _ladderController.PitchAlignProgress);
            }

            _player.transform.rotation = Quaternion.Euler(0f, _yaw, 0f);
            float leanRoll = _effectsCompositor.CombinedLeanRollDegrees();
            _cameraRoot.localRotation = Quaternion.Euler(_pitch, 0f, leanRoll);
        }

        private void LookAtLockTarget()
        {
            Vector3 to = LookLockTarget.position - _cameraRoot.position;
            if (to.sqrMagnitude < 0.0001f) return;

            float targetYaw = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;
            float targetPitch = -Mathf.Atan2(to.y, new Vector2(to.x, to.z).magnitude) * Mathf.Rad2Deg;
            // Exponential snap (big turns close most of the gap in the first frames) with a linear floor for the tail.
            float dt = Time.deltaTime;
            float catchUp = 1f - Mathf.Exp(-_lookLockSharpness * dt);
            float yawStep = Mathf.Max(_lookLockDegreesPerSecond * dt, Mathf.Abs(Mathf.DeltaAngle(_yaw, targetYaw)) * catchUp);
            float pitchStep = Mathf.Max(_lookLockDegreesPerSecond * dt, Mathf.Abs(Mathf.DeltaAngle(_pitch, targetPitch)) * catchUp);

            _yaw = Mathf.MoveTowardsAngle(_yaw, targetYaw, yawStep);
            _pitch = Mathf.Clamp(Mathf.MoveTowardsAngle(_pitch, targetPitch, pitchStep), _pitchMin, _pitchMax);

            _player.transform.rotation = Quaternion.Euler(0f, _yaw, 0f);
            _cameraRoot.localRotation = Quaternion.Euler(_pitch, 0f, _effectsCompositor.CombinedLeanRollDegrees());
        }

        // ignoreMoveState: MoveState is stale while the CC is off (operating a device), a sprint FOV would stick.
        private void TickFOV(float extraDeltaDegrees = 0f, bool ignoreMoveState = false)
        {
            float target = ignoreMoveState ? _walkFOV : _player.MoveState switch
            {
                PlayerMoveState.Running => _runFOV,
                PlayerMoveState.Crouching => _crouchFOV,
                PlayerMoveState.Exhausted => _exhaustedFOV,
                _ => _walkFOV
            };

            target += _effectsCompositor.CombinedFOVDeltaDegrees() + extraDeltaDegrees;

            float current = CameraFov.CurrentHorizontal(_camera);
            _camera.fieldOfView = CameraFov.ToCameraVertical(
                _camera, Mathf.Lerp(current, target, _fovSpeed * Time.deltaTime)
            );
        }

        private void TickCameraHeight()
        {
            float targetY = _player.MoveState == PlayerMoveState.Crouching
                ? _crouchingCameraY
                : _standingCameraY;

            _currentCameraY = Mathf.Lerp(
                _currentCameraY, targetY, _cameraHeightSpeed * Time.deltaTime
            );
        }

        private void TickHeadbob()
        {
            bool onLadder = _ladderController != null && _ladderController.IsClimbing;
            TickImpulse();

            // Ladders use rung impulses instead; MoveState/Velocity are stale while the CC is
            // disabled mid-climb, so the wave bob must stay off.
            bool shouldBob = !onLadder && _player.IsGrounded && _player.IsBodyMoving;

            if (!shouldBob)
            {
                _bobTimer = 0f;
                _gaitStateHash = 0;
                _bobOffset = Vector3.Lerp(_bobOffset, Vector3.zero, 8f * Time.deltaTime);
                return;
            }

            HeadbobProfile profile = _player.MoveState switch
            {
                PlayerMoveState.Running => _runBob,
                PlayerMoveState.Crouching => _crouchBob,
                PlayerMoveState.Exhausted => _exhaustedBob,
                _ => _walkBob
            };

            float previousTimer = _bobTimer;
            _gaitDrivesBob = TryGetGaitTimer(out float gaitTimer, out bool restarted);
            if (_gaitDrivesBob)
            {
                // The visible legs set the beat: the bob bottoms out and the footstep fires when a foot plants.
                _bobTimer = gaitTimer;
                if (restarted) previousTimer = gaitTimer;
            }
            else
            {
                _gaitStateHash = 0;
                _bobTimer += Time.deltaTime * profile.Frequency;
            }

            float wave = Mathf.Sin(_bobTimer);
            // Centered on the eye height: mid -> up -> mid -> down (foot plant, every PI) -> mid, one bump per step.
            // The old Abs(Sin) only went up, so the full amplitude lifted the camera into low ceilings.
            float verticalOffset = -Mathf.Cos(2f * _bobTimer) * _bobVerticalScale;

            // Gait phase: the first half cycle stands on the left foot, so the head sways left (-x).
            _bobOffset = new Vector3(
                -wave * profile.HorizontalAmplitude,
                verticalOffset * profile.VerticalAmplitude,
                0f
            );

            FireBobStepAtBottom(previousTimer, _bobTimer);
        }

        /// <summary>
        /// Bob timer (radians, 2 PI per gait cycle, left plant at whole cycles) from the first-person clone's legs.
        /// <paramref name="restarted"/>: the cycle counter began anew (new state, landing, bob resumed): no step for that jump.
        /// False (timer fallback) while the clone is off, hidden or airborne.
        /// </summary>
        private bool TryGetGaitTimer(out float timer, out bool restarted)
        {
            timer = 0f;
            restarted = false;
            FirstPersonBody body = _components != null && _components.BodyAnimator != null ? _components.BodyAnimator.FirstPerson : null;
            if (body == null || !body.TryGetGaitCycles(out float cycles, out int stateHash)) return false;

            restarted = stateHash != _gaitStateHash || cycles < _gaitCycles;
            _gaitStateHash = stateHash;
            _gaitCycles = cycles;
            timer = cycles * 2f * Mathf.PI;
            return true;
        }

        // The footfall is the bottom of the wave, every PI radians. Comparing half-cycle indices
        // is frame-time independent, so a large deltaTime can never skip a footstep.
        private void FireBobStepAtBottom(float previousTimer, float currentTimer)
        {
            int previousHalfCycle = Mathf.FloorToInt(previousTimer / Mathf.PI);
            int currentHalfCycle = Mathf.FloorToInt(currentTimer / Mathf.PI);

            if (currentHalfCycle == previousHalfCycle) return;
            // Crossing into half cycle k = the timer just passed k*PI, i.e. gait cycle k/2: even = left plant.
            LastStepFoot = _gaitDrivesBob ? (currentHalfCycle & 1) : -1;
            OnBobStep?.Invoke();
        }

        private void TickImpulse()
        {
            if (_impulseTimer <= 0f) return;
            _impulseTimer -= Time.deltaTime;
        }

        /// <summary>
        /// One-shot camera bob impulse, decoupled from the continuous walk bob wave.
        /// Called by LadderClimbController on each rung so climbing gets a bob-like
        /// "footfall" feel without pretending the player is walking.
        /// </summary>
        public void TriggerBobImpulse(float amplitude)
        {
            _impulseTimer = ImpulseDuration;
            _impulseAmplitude = amplitude;
            LastStepFoot = -1;
            OnBobStep?.Invoke();
        }

        private Vector3 GetImpulseOffset()
        {
            if (_impulseTimer <= 0f) return Vector3.zero;
            float t = _impulseTimer / ImpulseDuration;
            return Vector3.up * (_impulseAmplitude * t * Mathf.Sin(t * Mathf.PI));
        }

        private void ApplyCameraPosition()
        {
            float ladderShake = _ladderController != null ? _ladderController.CameraShakeOffset : 0f;
            Vector3 impulse = GetImpulseOffset();
            Vector3 fxShake = _effectsCompositor.CombinedShakeOffset();
            float nod = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(_lookDownEyeStart, Mathf.Max(_lookDownEyeStart + 0.01f, _lookDownEyeEnd), _pitch));
            LookDownEyeOffset = new Vector3(0f, -_lookDownEyeDrop * nod, _lookDownEyeForward * nod);

            _cameraRoot.localPosition = new Vector3(
                _bobOffset.x + fxShake.x,
                _currentCameraY + _bobOffset.y + ladderShake + impulse.y + fxShake.y,
                _bobOffset.z + fxShake.z
            ) + LookDownEyeOffset;
        }
    }

    /// <summary>Headbob parameters for one movement state.</summary>
    [Serializable]
    public class HeadbobProfile
    {
        [Tooltip("Bob speed (radians/s, PI = one step) only when the first-person body is off/hidden; otherwise its legs set the beat.")]
        public float Frequency;

        [Tooltip("Y half-swing around eye height (meters, times PlayerCameraController._bobVerticalScale). -Cos(2t): one bump per step.")]
        public float VerticalAmplitude;

        [Tooltip("X amplitude (meters). Sin: one sway per cycle.")]
        public float HorizontalAmplitude;

        public static HeadbobProfile Walk() => new()
        {
            Frequency = 1.8f,
            VerticalAmplitude = 0.040f,
            HorizontalAmplitude = 0.020f
        };

        public static HeadbobProfile Run() => new()
        {
            Frequency = 2.8f,
            VerticalAmplitude = 0.070f,
            HorizontalAmplitude = 0.040f
        };

        public static HeadbobProfile Crouch() => new()
        {
            Frequency = 1.2f,
            VerticalAmplitude = 0.020f,
            HorizontalAmplitude = 0.010f
        };

        public static HeadbobProfile Exhausted() => new()
        {
            Frequency = 1.4f,
            VerticalAmplitude = 0.060f,
            HorizontalAmplitude = 0.030f
        };
    }
}