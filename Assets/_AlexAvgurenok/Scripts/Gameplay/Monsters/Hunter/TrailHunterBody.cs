using Avgurenok.API;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The hunter's body: the player model, but wrong. Lives on Body next to the Animator (same controller
    /// as the player). Purely local: each client derives locomotion from root motion (NetworkTransform)
    /// and the lunge from TrailHunter.IsLunging.
    ///
    /// Stop-motion: the body is only visible as a one-frame pose flash on each step (TrailHunterFootsteps.OnStep);
    /// during the lunge it updates every frame so the arms track the victim smoothly. The head always faces
    /// the viewer's camera with no neck limits.
    ///
    /// Wrong skeleton: bones are lengthened by offsetting the CHILD bone (localPosition x k) rather than scaling,
    /// which would also inflate thickness and everything down the chain. Lengths are reapplied after every
    /// Animator.Update, since the humanoid can restore avatar positions.
    ///
    /// Lunge: both hands IK forward toward the victim (IK Pass is enabled on the last layer of the Forgotten
    /// controller). The victim's camera is locked to the hunter (PlayerCameraController.LookLockTarget).
    /// </summary>
    [RequireComponent(typeof(Animator))]
    public class TrailHunterBody : MonoBehaviour
    {
        [SerializeField, RequiredValue] private Animator _animator;
        [SerializeField, RequiredValue] private TrailHunter _hunter;

        [Header("Stop-motion")]
        [SerializeField, Min(1f)] private float _minFps = 6f;
        [SerializeField, Min(1f)] private float _maxFps = 8f;

        [Header("Size")]
        [Tooltip("Uniform scale of the whole body, including thickness. Bone lengthening is applied on top.")]
        [SerializeField, Min(0.1f)] private float _scale = 2.5f;
        [Tooltip("Width and depth relative to height: <1 = thinner. Root scale on X/Z.")]
        [SerializeField, Range(0.3f, 1f)] private float _thinness = 0.7f;

        [Header("Bone Lengths (x original)")]
        [SerializeField] private float _neck = 2f;
        [SerializeField] private float _upperArm = 1.6f;
        [Tooltip("The forearm has no factor: it is solved so the fingertips of a hanging arm sit this high above the ankle (original model meters, before scale). Longer fingers = shorter forearm; total arm length stays the same.")]
        [SerializeField] private float _fingertipAboveAnkle = 0.04f;
        [SerializeField] private float _fingers = 2.5f;
        [Tooltip("Thigh. Height comes from legs and torso; shoulder and hip width stay the same.")]
        [SerializeField] private float _thigh = 1.7f;
        [SerializeField] private float _shin = 1.8f;
        [Tooltip("Spine: the segments up to chest and upper chest.")]
        [SerializeField] private float _spine = 1.15f;
        [Tooltip("Scale of the hands including fingers: thick, bulky palms on long arms.")]
        [SerializeField] private float _handScale = 2f;

        [Header("Appearance")]
        [Tooltip("How long the body stays visible after a step, seconds. It is invisible between steps.")]
        [SerializeField, Min(0.01f)] private float _stepFlashSeconds = 0.09f;

        [Header("Wrong Pose")]
        [Tooltip("Constant sideways head tilt (degrees).")]
        [SerializeField] private float _headTilt = 24f;
        [Tooltip("How far (m) the head extends out of the neck toward the viewer's camera, always.")]
        [SerializeField, Min(0f)] private float _headShiftToViewer = 0.45f;
        [Tooltip("Chance of a random joint twitch on each stop-motion frame.")]
        [SerializeField, Range(0f, 1f)] private float _twitchChance = 0.12f;
        [SerializeField] private float _twitchDegrees = 45f;
        [Tooltip("How many stop-motion frames a twitch lasts while fading.")]
        [SerializeField, Min(1)] private int _twitchFrames = 3;

        [Header("Flash Gait")]
        [Tooltip("How much wider the legs swing forward/back than in the clip. Each flash shows a clearly different step.")]
        [SerializeField, Min(1f)] private float _strideAmplify = 1.8f;

        [Header("Lunge: Leap")]
        [Tooltip("Legs during the lunge: thigh back (Front-Back muscle, -1..1).")]
        [SerializeField, Range(-1f, 1f)] private float _lungeThighBack = -0.45f;
        [Tooltip("Legs during the lunge: knee bent (Stretch muscle, -1 = fully).")]
        [SerializeField, Range(-1f, 1f)] private float _lungeKneeBend = -0.55f;
        [Tooltip("How many meters the body drops during the lunge to fly at the victim's level.")]
        [SerializeField, Min(0f)] private float _lungeDropMeters = 1.1f;
        [Tooltip("How far beyond the victim's shoulders the palms are spread (m, each side): a hug, not a choke.")]
        [SerializeField, Min(0f)] private float _hugHalfWidth = 0.75f;
        [Tooltip("Palms at the victim's shoulder level: this many meters below their eyes.")]
        [SerializeField] private float _hugBelowEyes = 0.3f;

        [Header("Lunge: Palms")]
        [Tooltip("Spread muscle sign per finger (thumb, index, middle, ring, little): which humanoid direction means 'splay'. Measured empirically; don't change without reason.")]
        [SerializeField] private float[] _spreadSigns = { -1f, 1f, -1f, -1f, 1f };
        [Tooltip("Fingers during the lunge: 1 = straight, fully splayed.")]
        [SerializeField, Range(0f, 1f)] private float _fingersSplay = 1f;
        [Tooltip("How far the fingers tilt forward toward the victim (0 = straight up, 1 = 45 degrees).")]
        [SerializeField, Range(0f, 1f)] private float _fingersTiltToVictim = 0.35f;

        [Header("Lunge: Arms Toward Victim")]
        [Tooltip("Fraction of arm length toward the target: >1 = arm pulled taut.")]
        [SerializeField] private float _reachFactor = 1.05f;
        [Tooltip("How much the IK weight changes per stop-motion frame: the arms fly up in 2 frames.")]
        [SerializeField, Range(0.05f, 1f)] private float _armsBlendPerFrame = 0.5f;

        private static readonly int VelXId = Animator.StringToHash("VelX");
        private static readonly int VelZId = Animator.StringToHash("VelZ");
        private static readonly int SpeedId = Animator.StringToHash("Speed");
        private static readonly int LocoSpeedId = Animator.StringToHash("LocoSpeed");
        private static readonly int GroundedId = Animator.StringToHash("Grounded");

        private struct Stretch
        {
            public Transform Bone;
            public Vector3 BindLocalPosition;
            public float Factor;
        }

        private static readonly HumanBodyBones[] TwitchBones =
        {
            HumanBodyBones.Neck, // never the head: it always faces the camera
            HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm,
            HumanBodyBones.LeftHand, HumanBodyBones.RightHand,
            HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm,
        };

        private Stretch[] _stretches;
        private Renderer[] _renderers;
        private Transform _head;
        private Transform _leftShoulder;
        private Transform _rightShoulder;
        private float _armLength;

        private float _sinceStep;
        private float _nextStepInterval;
        private float _armsWeight;

        private Transform _twitchBone;
        private Quaternion _twitchOffset;
        private int _twitchFramesLeft;
        private bool _dissolved;
        private bool _visible = true;
        private float _flashLeft;
        private bool _stepPending;
        private TrailHunterFootsteps _footsteps;
        private PlayerCameraController _lockedCamera;
        private Vector3 _restLocalPosition;
        private bool _pinned;

        // Parts disabled by the builder (hair, respirator...) stay hidden during flashes.
        private readonly System.Collections.Generic.HashSet<Renderer> _hidden = new();

        private readonly System.Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private void Awake()
        {
            _animator.enabled = false; // we call Update(dt) ourselves on stop-motion frames
            _renderers = GetComponentsInChildren<Renderer>(true);
            foreach (Renderer r in _renderers) if (!r.enabled) _hidden.Add(r);
            _head = _animator.GetBoneTransform(HumanBodyBones.Head);
            _leftShoulder = _animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            _rightShoulder = _animator.GetBoneTransform(HumanBodyBones.RightUpperArm);

            _footsteps = _hunter.GetComponent<TrailHunterFootsteps>();

            transform.localScale = Vector3.Scale(transform.localScale,
                new Vector3(_scale * _thinness, _scale, _scale * _thinness));
            // In bind pose the head faces the same way as the body: capture the body-to-bone rotation.
            _headFromBody = Quaternion.Inverse(transform.rotation) * _head.rotation;
            float legBefore = LegLength();
            CaptureSoleHeights();
            CollectStretches();
            ApplyStretches();
            AddForearmsToBoots();
            _headRestLocal = _head.localPosition;

            _poseHandler = new HumanPoseHandler(_animator.avatar, transform);
            _thighMuscles = new[] { Muscle("Left Upper Leg Front-Back"), Muscle("Right Upper Leg Front-Back") };
            _kneeMuscles = new[] { Muscle("Left Lower Leg Stretch"), Muscle("Right Lower Leg Stretch") };
            _fingerStretch = new int[FingerNames.Length][];
            _fingerSpread = new int[FingerNames.Length][];
            for (int f = 0; f < FingerNames.Length; f++)
            {
                string n = FingerNames[f];
                _fingerStretch[f] = new[]
                {
                    Muscle($"Left {n} 1 Stretched"), Muscle($"Left {n} 2 Stretched"), Muscle($"Left {n} 3 Stretched"),
                    Muscle($"Right {n} 1 Stretched"), Muscle($"Right {n} 2 Stretched"), Muscle($"Right {n} 3 Stretched"),
                };
                _fingerSpread[f] = new[] { Muscle($"Left {n} Spread"), Muscle($"Right {n} Spread") };
            }
            CaptureHandFrames();
            // Longer legs raise the body root, otherwise the feet sink underground.
            transform.localPosition += Vector3.up * (LegLength() - legBefore);
            _restLocalPosition = transform.localPosition;
            SetVisible(false);

            Transform elbow = _animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
            Transform hand = _animator.GetBoneTransform(HumanBodyBones.RightHand);
            _armLength = Vector3.Distance(_rightShoulder.position, elbow.position)
                       + Vector3.Distance(elbow.position, hand.position);

            _nextStepInterval = RollInterval();
        }

        private void OnEnable()
        {
            if (_hunter != null) _hunter.OnDissolveStarted += HandleDissolve;
            if (_footsteps != null) _footsteps.OnStep += HandleStep;
        }

        private void OnDisable()
        {
            if (_hunter != null) _hunter.OnDissolveStarted -= HandleDissolve;
            if (_footsteps != null) _footsteps.OnStep -= HandleStep;
            ReleaseCamera();
        }

        // Vanishes instantly on strike; the frost burst on the victim covers the moment.
        private void HandleDissolve()
        {
            _dissolved = true;
            SetVisible(false);
            ReleaseCamera();
        }

        private void HandleStep()
        {
            _stepPending = true;
            _flashLeft = _stepFlashSeconds;
            Unpin(); // new step, new standing spot
        }

        // A step flash is a still figure: the body detaches from the moving root and stays where the step landed.
        // Purely local; server and hunt speed are untouched.
        private void Pin()
        {
            if (_pinned) return;
            _pinned = true;
            _pinPosition = transform.position;
            _pinRotation = transform.rotation;
        }

        private void Unpin()
        {
            if (!_pinned) return;
            _pinned = false;
            transform.localPosition = _restLocalPosition;
            transform.localRotation = Quaternion.identity;
        }

        private Vector3 _pinPosition;
        private Quaternion _pinRotation;
        private Quaternion _headFromBody = Quaternion.identity;
        private Vector3 _headRestLocal;
        private HumanPoseHandler _poseHandler;
        private HumanPose _pose;
        private int[] _thighMuscles, _kneeMuscles;
        private int[][] _fingerStretch;   // [finger] -> 1/2/3 Stretched muscles, both hands
        private int[][] _fingerSpread;    // [finger] -> left and right Spread
        private Quaternion _leftHandFromFrame, _rightHandFromFrame;
        private static readonly string[] FingerNames = { "Thumb", "Index", "Middle", "Ring", "Little" };
        private Transform _victim;
        private Camera _viewer;

        /// <summary>Player eye height above root; arm target when the victim's head can't be found.</summary>
        private const float VictimEyeHeight = 1.6f;

        /// <summary>
        /// Invisible between steps; one pose frame and a brief flash per step. Fully visible during the lunge.
        /// </summary>
        private void LateUpdate()
        {
            if (_dissolved) return;

            bool lunging = _hunter.IsLunging;
            UpdateCameraLock(lunging);

            _flashLeft -= Time.deltaTime;
            bool flashing = !lunging && _flashLeft > 0f;
            SetVisible(lunging || flashing);

            _sinceStep += Time.deltaTime;
            // Every frame during the lunge: the arms track the victim's head smoothly.
            bool frameDue = lunging || _stepPending;
            if (frameDue) StepFrame();
            LatePin(flashing);
            LookAtViewer();
        }

        /// <summary>
        /// The head always looks straight at this client's camera, every frame, with no limits: from behind,
        /// the neck twists all the way around. Applied as a world rotation over the pose; the side tilt is kept.
        /// </summary>
        private void LookAtViewer()
        {
            if (!_visible) return;
            if (_viewer == null && _registry.Value.TryGetFirst(out PlayerCameraController camera)) _viewer = camera.Camera;
            Camera viewer = _viewer != null ? _viewer : Camera.main;
            if (viewer == null) return;

            Vector3 toViewer = viewer.transform.position - _head.position;
            if (toViewer.sqrMagnitude < 0.0001f) return;

            Quaternion look = Quaternion.LookRotation(toViewer, Vector3.up);
            _head.rotation = look * Quaternion.AngleAxis(_headTilt, Vector3.forward) * _headFromBody;

            // Offset from the neck pose (set by ApplyStretches), not last frame, so it doesn't accumulate.
            // InverseTransformVector removes the body scale.
            _head.localPosition = _headRestLocal
                + _head.parent.InverseTransformVector(toViewer.normalized * _headShiftToViewer);
        }

        // Victim's head on any peer: local player = camera, remote = root + eye height.
        private Vector3 VictimHeadPosition()
        {
            if (_victim == null)
            {
                NetworkManager network = NetworkManager.Singleton;
                // Not GetPlayerNetworkObject: server-only for other players' objects (null + error on clients).
                var players = network != null && network.SpawnManager != null
                    ? network.SpawnManager.GetPlayerNetworkObjects(_hunter.TargetClientId)
                    : null;
                NetworkObject player = players != null && players.Count > 0 ? players[0] : null;
                if (player != null) _victim = player.transform;
            }

            if (_lockedCamera != null) return _lockedCamera.Camera.transform.position;
            return _victim != null
                ? _victim.position + Vector3.up * VictimEyeHeight
                : _head.position + transform.forward * 3f;
        }

        private void StepFrame()
        {
            _stepPending = false;

            float stepDelta = _sinceStep;
            if (stepDelta <= 0f) return;
            _sinceStep = 0f;
            _nextStepInterval = RollInterval();

            bool lunging = _hunter.IsLunging;
            _armsWeight = Mathf.MoveTowards(_armsWeight, lunging ? 1f : 0f, _armsBlendPerFrame);

            if (lunging)
            {
                // No walking in the lunge: idle base with legs tucked back like a leap.
                PushLocomotion(Vector2.zero, 1f);
                _animator.Update(stepDelta);
                ShapeLegs(amplify: 1f, tuck: true);
            }
            else
            {
                // Each flash advances exactly half a walk cycle, so a different leg leads every time.
                PushLocomotion(new Vector2(0f, PlayerLocomotionClips.WalkSpeed), 1f);
                _animator.Update(0f);
                float halfCycle = 0.5f * _animator.GetCurrentAnimatorStateInfo(0).length;
                _animator.Update(halfCycle > 0.01f ? halfCycle : stepDelta);
                ShapeLegs(_strideAmplify, tuck: false);
            }

            ApplyStretches();
            _headRestLocal = _head.localPosition;
            ApplyWrongPose();
            PlantFeet();
            if (lunging) TurnPalmsToVictim();
        }

        private Transform _leftFoot, _rightFoot, _leftToes, _rightToes;
        private float _ankleAboveSole, _toesAboveSole;

        // In bind pose the soles rest on the body root: capture ankle and toe heights above the sole.
        private void CaptureSoleHeights()
        {
            _leftFoot = _animator.GetBoneTransform(HumanBodyBones.LeftFoot);
            _rightFoot = _animator.GetBoneTransform(HumanBodyBones.RightFoot);
            _leftToes = _animator.GetBoneTransform(HumanBodyBones.LeftToes);
            _rightToes = _animator.GetBoneTransform(HumanBodyBones.RightToes);
            _ankleAboveSole = _leftFoot.position.y - transform.position.y;
            _toesAboveSole = _leftToes != null ? _leftToes.position.y - transform.position.y : 0f;
        }

        /// <summary>
        /// The humanoid places the hips by the ORIGINAL skeleton's proportions, but our legs are longer, so feet
        /// sink. After each frame the body is shifted so the lowest sole sits exactly on the hunter root.
        /// </summary>
        private void PlantFeet()
        {
            if (_hunter.IsLunging)
            {
                // Airborne during the lunge, lowered toward the victim's face.
                transform.localPosition = _restLocalPosition;
                transform.position += Vector3.down * (_lungeDropMeters * _armsWeight);
                return;
            }

            float lowest = Mathf.Min(SoleY(_leftFoot, _leftToes), SoleY(_rightFoot, _rightToes));
            transform.position += Vector3.up * (_hunter.transform.position.y - lowest);
        }

        private float SoleY(Transform foot, Transform toes)
        {
            float sole = foot.position.y - _ankleAboveSole;
            return toes != null ? Mathf.Min(sole, toes.position.y - _toesAboveSole) : sole;
        }

        private void LatePin(bool flashing)
        {
            if (!flashing) { Unpin(); return; }
            Pin();
            transform.SetPositionAndRotation(_pinPosition, _pinRotation);
        }

        private void SetVisible(bool visible)
        {
            if (_visible == visible) return;
            _visible = visible;
            foreach (Renderer r in _renderers) r.enabled = visible && !_hidden.Contains(r);
        }

        private float LegLength()
        {
            Transform hip = _animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            Transform knee = _animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
            Transform foot = _animator.GetBoneTransform(HumanBodyBones.LeftFoot);
            return Vector3.Distance(hip.position, knee.position) + Vector3.Distance(knee.position, foot.position);
        }

        // During the lunge the victim can only look at the hunter: the camera snaps to it and is locked.
        private void UpdateCameraLock(bool lunging)
        {
            if (!lunging) { ReleaseCamera(); return; }
            if (_lockedCamera != null) return;

            NetworkManager network = NetworkManager.Singleton;
            if (network == null || _hunter.TargetClientId != network.LocalClientId) return;
            if (!_registry.Value.TryGetFirst(out PlayerCameraController camera)) return;

            _lockedCamera = camera;
            _lockedCamera.LookLockTarget = _head;
        }

        private void ReleaseCamera()
        {
            if (_lockedCamera == null) return;
            if (_lockedCamera.LookLockTarget == _head)
                _lockedCamera.LookLockTarget = null;
            _lockedCamera = null;
        }

        private float RollInterval() => 1f / Random.Range(_minFps, _maxFps);

        // Walk only, never run: the blend tree always gets walk speed (or zero in the lunge).
        private void PushLocomotion(Vector2 planarVelocity, float locoMultiplier)
        {
            _animator.SetFloat(VelXId, planarVelocity.x);
            _animator.SetFloat(VelZId, planarVelocity.y);
            _animator.SetFloat(SpeedId, planarVelocity.magnitude);
            _animator.SetFloat(LocoSpeedId, locoMultiplier);
            _animator.SetBool(GroundedId, true);
        }

        /// <summary>
        /// FBX hand axes are arbitrary, so capture them in bind (T-pose): fingers out along the arm, palm down,
        /// thumb forward. Stores the bone rotation relative to that frame.
        /// </summary>
        private void CaptureHandFrames()
        {
            Transform left = _animator.GetBoneTransform(HumanBodyBones.LeftHand);
            Transform right = _animator.GetBoneTransform(HumanBodyBones.RightHand);
            Quaternion leftFrame = Quaternion.LookRotation(-transform.right, transform.up);
            Quaternion rightFrame = Quaternion.LookRotation(transform.right, transform.up);
            _leftHandFromFrame = Quaternion.Inverse(leftFrame) * left.rotation;
            _rightHandFromFrame = Quaternion.Inverse(rightFrame) * right.rotation;
        }

        /// <summary>
        /// Palms toward the victim, fingers up (tilted slightly toward them), so the thumbs face each other.
        /// Frame: forward = fingers, up = back of the hand.
        /// </summary>
        private void TurnPalmsToVictim()
        {
            Vector3 victim = VictimHeadPosition();
            TurnPalm(_animator.GetBoneTransform(HumanBodyBones.LeftHand), _leftHandFromFrame, victim);
            TurnPalm(_animator.GetBoneTransform(HumanBodyBones.RightHand), _rightHandFromFrame, victim);
        }

        private void TurnPalm(Transform hand, Quaternion fromFrame, Vector3 victim)
        {
            Vector3 toVictim = victim - hand.position;
            Vector3 flat = new Vector3(toVictim.x, 0f, toVictim.z);
            Vector3 palm = flat.sqrMagnitude > 0.0001f ? flat.normalized : transform.forward;
            Vector3 fingers = (Vector3.up + palm * _fingersTiltToVictim).normalized;
            Quaternion target = Quaternion.LookRotation(fingers, -palm) * fromFrame;
            hand.rotation = Quaternion.Slerp(hand.rotation, target, _armsWeight);
        }

        private static int Muscle(string name) => System.Array.IndexOf(HumanTrait.MuscleName, name);

        /// <summary>
        /// Shapes the legs via humanoid muscles, independent of FBX bone axes. Walk: thigh swing x amplify.
        /// Lunge: thighs back, knees bent. Bone lengths are reapplied afterwards by ApplyStretches.
        /// </summary>
        private void ShapeLegs(float amplify, bool tuck)
        {
            _poseHandler.GetHumanPose(ref _pose);
            for (int i = 0; i < 2; i++)
            {
                if (tuck)
                {
                    _pose.muscles[_thighMuscles[i]] = _lungeThighBack;
                    _pose.muscles[_kneeMuscles[i]] = _lungeKneeBend;
                }
                else _pose.muscles[_thighMuscles[i]] = Mathf.Clamp(_pose.muscles[_thighMuscles[i]] * amplify, -1f, 1f);
            }

            // Fingers straight and fully splayed during the lunge.
            if (tuck)
            {
                float w = _fingersSplay * _armsWeight;
                for (int f = 0; f < FingerNames.Length; f++)
                {
                    foreach (int m in _fingerStretch[f])
                        _pose.muscles[m] = Mathf.Lerp(_pose.muscles[m], 1f, w);
                    float sign = f < _spreadSigns.Length ? _spreadSigns[f] : 1f;
                    foreach (int m in _fingerSpread[f])
                        _pose.muscles[m] = Mathf.Lerp(_pose.muscles[m], sign, w);
                }
            }
            _poseHandler.SetHumanPose(ref _pose);
        }

        private void OnAnimatorIK(int layerIndex)
        {
            if (layerIndex != _animator.layerCount - 1) return;

            ReachArm(AvatarIKGoal.LeftHand, AvatarIKHint.LeftElbow, _leftShoulder);
            ReachArm(AvatarIKGoal.RightHand, AvatarIKHint.RightElbow, _rightShoulder);
        }

        private void ReachArm(AvatarIKGoal goal, AvatarIKHint hint, Transform shoulder)
        {
            _animator.SetIKPositionWeight(goal, _armsWeight);
            _animator.SetIKRotationWeight(goal, _armsWeight);
            _animator.SetIKHintPositionWeight(hint, _armsWeight);
            if (_armsWeight <= 0f) return;

            // Hug: palms beside the victim at shoulder level, wider than the shoulders (embrace, not choke).
            // Beyond arm length the arm is pulled taut in that direction.
            Vector3 victimHead = VictimHeadPosition();
            Vector3 toVictim = victimHead - transform.position;
            Vector3 side = Vector3.Cross(Vector3.up, new Vector3(toVictim.x, 0f, toVictim.z)).normalized;
            if (side.sqrMagnitude < 0.0001f) side = transform.right;
            float sign = goal == AvatarIKGoal.RightHand ? 1f : -1f;
            Vector3 hugPoint = victimHead + Vector3.down * _hugBelowEyes + side * (sign * _hugHalfWidth);

            Vector3 toHug = hugPoint - shoulder.position;
            Vector3 direction = toHug.sqrMagnitude > 0.0001f ? toHug.normalized : transform.forward;
            Vector3 target = shoulder.position + direction * Mathf.Min(toHug.magnitude, _armLength * _reachFactor);
            _animator.SetIKPosition(goal, target);
            _animator.SetIKRotation(goal, Quaternion.LookRotation(direction, Vector3.up));
            // Elbows out so the arms don't sag.
            _animator.SetIKHintPosition(hint, shoulder.position + (shoulder.position - transform.position).normalized * 0.2f
                                              + direction * 0.3f);
        }

        private void CollectStretches()
        {
            var list = new System.Collections.Generic.List<Stretch>();
            void Add(HumanBodyBones bone, float factor)
            {
                Transform t = _animator.GetBoneTransform(bone);
                if (t != null) list.Add(new Stretch { Bone = t, BindLocalPosition = t.localPosition, Factor = factor });
            }

            Add(HumanBodyBones.Neck, _neck);                 // neck = chest->neck + neck->head segments
            Add(HumanBodyBones.Head, _neck);
            Add(HumanBodyBones.LeftLowerArm, _upperArm);
            Add(HumanBodyBones.RightLowerArm, _upperArm);
            Add(HumanBodyBones.LeftLowerLeg, _thigh);
            Add(HumanBodyBones.RightLowerLeg, _thigh);
            Add(HumanBodyBones.Chest, _spine);
            Add(HumanBodyBones.UpperChest, _spine);
            Add(HumanBodyBones.LeftFoot, _shin);
            Add(HumanBodyBones.RightFoot, _shin);

            // Fingers: all phalanges except proximal (those set palm width, not finger length).
            for (var b = HumanBodyBones.LeftThumbIntermediate; b <= HumanBodyBones.RightLittleDistal; b++)
            {
                int indexInFinger = ((int)b - (int)HumanBodyBones.LeftThumbProximal) % 3;
                if (indexInFinger != 0) Add(b, _fingers);
            }

            _stretches = list.ToArray();

            foreach (HumanBodyBones hand in new[] { HumanBodyBones.LeftHand, HumanBodyBones.RightHand })
            {
                Transform t = _animator.GetBoneTransform(hand);
                if (t != null) t.localScale *= _handScale;
            }
        }

        /// <summary>
        /// Arms reach the boots: forearm length is solved from the actual shoulder height above the ankle after
        /// all leg, torso and finger stretches, so fingertips stay at the boots whatever those are set to.
        /// </summary>
        private void AddForearmsToBoots()
        {
            Transform shoulder = _animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            Transform elbow = _animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
            Transform hand = _animator.GetBoneTransform(HumanBodyBones.LeftHand);
            Transform ankle = _animator.GetBoneTransform(HumanBodyBones.LeftFoot);

            // Measure in unscaled body space: in bind pose the arms are horizontal and squashed by _thinness,
            // but they hang vertically at full height. World T-pose lengths were off by 1/_thinness.
            Vector3 L(Transform t) => transform.InverseTransformPoint(t.position);

            float shoulderHeight = L(shoulder).y - L(ankle).y;
            // Fingers are already stretched and hand-scaled; their length comes out of the forearm budget.
            Transform proximal = _animator.GetBoneTransform(HumanBodyBones.LeftMiddleProximal);
            Transform intermediate = _animator.GetBoneTransform(HumanBodyBones.LeftMiddleIntermediate);
            Transform distal = _animator.GetBoneTransform(HumanBodyBones.LeftMiddleDistal);
            float handReach = Vector3.Distance(L(hand), L(proximal))
                            + Vector3.Distance(L(proximal), L(intermediate))
                            + 2f * Vector3.Distance(L(intermediate), L(distal)); // last phalanx ~ middle one
            float wristTarget = shoulderHeight - _fingertipAboveAnkle - handReach;
            float upper = Vector3.Distance(L(shoulder), L(elbow));
            float forearm = Vector3.Distance(L(elbow), L(hand));
            float factor = Mathf.Max(1f, (wristTarget - upper) / Mathf.Max(forearm, 0.0001f));

            var list = new System.Collections.Generic.List<Stretch>(_stretches);
            foreach (HumanBodyBones bone in new[] { HumanBodyBones.LeftHand, HumanBodyBones.RightHand })
            {
                Transform t = _animator.GetBoneTransform(bone);
                list.Add(new Stretch { Bone = t, BindLocalPosition = t.localPosition, Factor = factor });
            }
            _stretches = list.ToArray();
            ApplyStretches();
        }

        private void ApplyStretches()
        {
            foreach (Stretch s in _stretches)
                s.Bone.localPosition = s.BindLocalPosition * s.Factor;
        }

        private void ApplyWrongPose()
        {
            // No twitches during the lunge: the arms reach cleanly, and it runs at 60 fps, not 7.
            if (_hunter.IsLunging) return;

            if (_twitchFramesLeft <= 0 && Random.value < _twitchChance)
            {
                _twitchBone = _animator.GetBoneTransform(TwitchBones[Random.Range(0, TwitchBones.Length)]);
                _twitchOffset = Quaternion.AngleAxis(_twitchDegrees * Random.Range(0.5f, 1f), Random.onUnitSphere);
                _twitchFramesLeft = _twitchFrames;
            }

            if (_twitchFramesLeft > 0 && _twitchBone != null)
            {
                float fade = _twitchFramesLeft / (float)_twitchFrames;
                _twitchBone.rotation = Quaternion.Slerp(Quaternion.identity, _twitchOffset, fade) * _twitchBone.rotation;
                _twitchFramesLeft--;
            }
        }
    }
}
