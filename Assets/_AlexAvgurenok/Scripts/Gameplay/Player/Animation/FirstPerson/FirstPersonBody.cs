using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The owner's own torso and legs in first person: a LOCAL-ONLY clone of the Forgotten model (no netcode, owner only,
    /// created by PlayerBodyAnimator.ApplyOwnership). The networked body stays ShadowsOnly at 12 Hz and keeps serving the
    /// shadow, corpse pose, hat, ghost and damage view; this one is animated EVERY frame from the same PlayerAnimNetState.
    ///
    /// Order 510: after PlayerCameraController(-2000), HeldItemBase(0) and PlayerBodyAnimator(500), so later arm IK sees the
    /// final item pose. The Animator is disabled and updated by hand here.
    ///
    /// Placement: yaw = player yaw; the neck bone is held behind/below the camera by the settings offset. The root is placed
    /// BEFORE the update from the previous frame's neck-in-root offset, so the bones stay exact for anything that runs later.
    /// Horizontal follows the camera fully, vertical only within max shift of the feet.
    ///
    /// Looks: renderers mirror the networked body by name (enabled, sharedMaterials, property blocks) on retro ticks,
    /// minus the hidden head pieces. The clone casts no shadow (the old body does).
    /// </summary>
    [DefaultExecutionOrder(510)]
    public class FirstPersonBody : MonoBehaviour
    {
        private struct Mirror
        {
            public Renderer Source, Clone;
            public bool Hidden;
        }

        private PlayerBodyAnimator _source;
        private PlayerAnimationSync _sync;
        private Transform _playerRoot;
        private Transform _cameraRoot;
        private Animator _animator;
        private Transform _neck;
        private Transform _head;
        private Mirror[] _mirrors;
        private MaterialPropertyBlock _block;
        private readonly List<Material> _materialsA = new();
        private readonly List<Material> _materialsB = new();

        private Quaternion _bodyLocalRotation;
        private Vector3 _bodyLocalPosition;
        private Vector3 _neckInRoot; // neck bone from the clone root, in the root's axes (previous update)
        private bool _hasNeck;
        private int _seenJumpCounter = -1;
        private int _seenThrowCounter = -1;
        private float _lookBodyWeight;
        private float _rootShift;
        private Vector3 _neckScale = Vector3.one, _headScale = Vector3.one;
        private float _lookDownT;
        private float _appliedBack, _lookDownDegrees, _neckCollapse;

        // Arms (phase 2): the right hand holds the viewmodel item, both hands hug a carried one, otherwise the clip plays.
        private Transform _rightHand, _leftHand, _rightShoulder, _chest;
        private float _armLength;
        private float _handBlendSeconds = 0.12f;
        private float _handWeight, _carryWeight;
        private float _leftActionWeight; // left hand of a held action (adrenalin self shot)
        private bool _leftActionActive;
        private Quaternion _leftActionRotation;
        private bool _handIkActive, _carryIkActive;
        private Quaternion _handRotationGoal, _carryRightRotation, _carryLeftRotation;
        private float _reachNeeded;
        private bool _visible;
        // Exact wrist goals of the item hand(s) this frame: humanoid IK lands a few cm off (arm stretch, retargeting) and
        // the miss changes with every step and turn, so the hand slid on the grip. PinArm re-solves after the update.
        private Transform _rightElbow, _leftElbow;
        private bool _holdPinActive;
        private Vector3 _holdWristGoal, _leftActionWrist;
        private float _holdPinMissCm;
        // Unclamped wrist the item grip asked for; beyond reach the ITEM is pulled in (looking up, long hold offsets).
        private HeldItemBase _holdItem;
        private Vector3 _holdWristRaw;
        private float _holdPullCm;

        // Phase 3: states. Station grips and dig share the networked body's solvers (PlayerBodyAnimator.ReachBothGrips/DigPose).
        private Transform _leftShoulder;
        private float _leftArmLength;
        private float _stationWeight, _digWeight;
        private PlayerComponentsContainer _player;
        private bool _suppressed;
        private string _suppressReason = "";
        private Vector3 _lastWrist, _lastElbowLocal;
        private Quaternion _lastHandRotation;
        private bool _hasLastHand;

        // Wall clipping: while the viewmodel item is drawn over geometry (HeldItem_Overlay), the bare hand/forearm mesh joins it.
        // The coat sleeve lives in the coat mesh and stays behind the wall.
        private GameObject _armObject;
        private int _armBodyLayer, _overlayLayer = -1;
        private HeldItemBase _clipItem;
        private HeldItemClipDetector _clipDetector;
        private bool _armOverlaid;

        /// <summary>Neck bone this far behind the camera along the yaw (m). Tunable live (cheat fpbody.offset).</summary>
        public float NeckBehind;
        /// <summary>Neck bone this far below the camera (m).</summary>
        public float NeckBelow;
        /// <summary>Largest vertical shift of the clone root from the feet (m).</summary>
        public float MaxVerticalShift;
        /// <summary>Largest vertical shift while crouched (m).</summary>
        public float CrouchMaxVerticalShift;
        /// <summary>Look-down back shift (m) and the pitch range (deg) it grows over; collapse the neck bone while looking down.</summary>
        public float LookDownBackShift, LookDownStart, LookDownEnd;
        public bool CollapseNeckLookingDown;
        /// <summary>Spine look-at weight at the full look-down (the base weight otherwise).</summary>
        public float LookDownLean;
        /// <summary>Collapse the head bone to ~0 after every update.</summary>
        public bool CollapseHead;
        /// <summary>Old-body shadow push (m) at the feet / on the body and the ramp heights above the feet (OwnerBodyShadow). Tunable live (cheat fpbody.shadow).</summary>
        public float ShadowPushFeet, ShadowPushBody, ShadowRampStart, ShadowRampEnd;

        /// <summary>Foot IK while the clone is lowered (crouch): on/off and the knee hint distance in front of the animated knee (m). Cheat fpbody.feet.</summary>
        /// <summary>Look-down lean-back of the clone about its feet: degrees per degree of pitch beyond LeanStart, capped at LeanMax. Cheat fpbody.lean.</summary>
        public float LeanPerDegree, LeanMax, LeanStart;
        private float _appliedLean, _leanCap;
        public float AppliedLean => _appliedLean;
        /// <summary>Free-arm swing exaggeration (cheat fpbody.swing); null until Init.</summary>
        public FirstPersonArmSwing Swing => _swing;
        public Transform LeftHand => _leftHand;
        public Transform RightHand => _rightHand;
        private FirstPersonArmSwing _swing;
        public bool FootIk;
        public float KneeForward;
        private float _footWeight, _footLift;
        /// <summary>Ankle heights above the feet plane (m), left and right: after foot IK they should equal the animated stance (~0.08) while crouched.</summary>
        public Vector2 AnkleHeights => _animator == null ? Vector2.zero : new Vector2(
            _animator.GetBoneTransform(HumanBodyBones.LeftFoot).position.y - _playerRoot.position.y,
            _animator.GetBoneTransform(HumanBodyBones.RightFoot).position.y - _playerRoot.position.y);
        public float FootWeight => _footWeight;

        /// <summary>
        /// Ankle of the planted foot in world space, for a footprint at the footfall (OnBobStep fires at the plant).
        /// <paramref name="foot"/>: 0 left, 1 right (gait phase, PlayerCameraController.LastStepFoot), -1 = unknown: the
        /// lower one (unreliable while crouched, the feet differ by mm). False while hidden or not animated.
        /// </summary>
        public bool TryGetPlantedAnkle(int foot, out Vector3 ankle, out bool isLeft)
        {
            ankle = default;
            isLeft = false;
            if (_animator == null || _suppressed || !isActiveAndEnabled) return false;
            Transform left = _animator.GetBoneTransform(HumanBodyBones.LeftFoot);
            Transform right = _animator.GetBoneTransform(HumanBodyBones.RightFoot);
            if (left == null || right == null) return false;
            isLeft = foot >= 0 ? foot == 0 : left.position.y <= right.position.y;
            ankle = isLeft ? left.position : right.position;
            return true;
        }
        public float FootLift => _footLift;

        /// <summary>Vertical shift the clone root got from the feet in the last frame (m); equals +-MaxVerticalShift when clamped.</summary>
        public float RootShift => _rootShift;
        /// <summary>Back shift applied in the last frame (m), the look-down pitch (deg) and the neck-collapse amount 0..1.</summary>
        public float BackShift => _appliedBack;
        public float LookDownDegrees => _lookDownDegrees;
        public float NeckCollapse => _neckCollapse;
        public Transform Neck => _neck;
        public Transform CameraRoot => _cameraRoot;
        public Transform PlayerRoot => _playerRoot;
        /// <summary>Right arm length of the clone (shoulder-elbow-wrist, m) and the wrist distance from the shoulder the last hold asked for (m).</summary>
        public float ArmLength => _armLength;
        public float ReachNeeded => _reachNeeded;
        public float HandWeight => _handWeight;
        public float CarryWeight => _carryWeight;
        /// <summary>Weight of the held action's left-hand goal on the clone (0 = the arm plays its clip).</summary>
        public float LeftActionWeight => _leftActionActive ? _leftActionWeight : 0f;
        /// <summary>How far (cm) humanoid IK left the item hand's wrist off its goal before PinArm fixed it (last frame).</summary>
        public float HoldPinMissCm => _holdPinMissCm;
        /// <summary>How far (cm) the item was pulled toward the shoulder last frame because its grip was out of reach.</summary>
        public float HoldPullCm => _holdPullCm;

        /// <summary>True when at least one renderer of the clone is enabled (refreshed with the mirror).</summary>
        public bool IsVisible => _visible;

        /// <summary>True while the clone is hidden on purpose (dead, ghost, death/spectate/device camera away from the eye).</summary>
        public bool IsSuppressed => _suppressed;
        public string SuppressReason => _suppressReason;
        public float StationWeight => _stationWeight;
        public float DigWeight => _digWeight;

        private static readonly int StandStateHash = Animator.StringToHash("Base.Stand");
        private static readonly int CrouchStateHash = Animator.StringToHash("Base.Crouch");

        /// <summary>
        /// Gait cycles of the locomotion tree the legs are playing (Stand/Crouch, base layer; the next state while blending
        /// into it): the builder aligns every clip so the left foot plants at whole cycles and the right one near the
        /// halves. <paramref name="stateHash"/> changes when the counter restarts. False while hidden (not animated) or airborne.
        /// </summary>
        public bool TryGetGaitCycles(out float cycles, out int stateHash)
        {
            cycles = 0f;
            stateHash = 0;
            if (_animator == null || _suppressed || !_hasNeck || !isActiveAndEnabled) return false;

            AnimatorStateInfo info = _animator.IsInTransition(0) ? _animator.GetNextAnimatorStateInfo(0) : _animator.GetCurrentAnimatorStateInfo(0);
            if (info.fullPathHash != StandStateHash && info.fullPathHash != CrouchStateHash) return false;
            cycles = info.normalizedTime;
            stateHash = info.fullPathHash;
            return true;
        }

        /// <summary>Builds the clone from the settings' model beside the networked body; null (error logged) when it can't be built.</summary>
        public static FirstPersonBody Create(PlayerBodyAnimator source, PlayerAnimationSync sync, Transform playerRoot,
            Transform cameraRoot, FirstPersonBodySettings settings)
        {
            if (settings.Model == null)
            {
                Debug.LogError("[FirstPersonBody] FirstPersonBodySettings has no model assigned.");
                return null;
            }

            GameObject go = Instantiate(settings.Model, playerRoot);
            go.name = "FirstPersonBody";
            go.transform.localPosition = source.transform.localPosition;
            go.transform.localRotation = source.transform.localRotation;
            go.transform.localScale = source.transform.localScale;
            SetLayerRecursive(go.transform, source.gameObject.layer);
            foreach (Collider c in go.GetComponentsInChildren<Collider>(true)) Destroy(c);

            var body = go.AddComponent<FirstPersonBody>();
            if (!body.Init(source, sync, playerRoot, cameraRoot, settings))
            {
                Destroy(go);
                return null;
            }
            return body;
        }

        private bool Init(PlayerBodyAnimator source, PlayerAnimationSync sync, Transform playerRoot, Transform cameraRoot,
            FirstPersonBodySettings settings)
        {
            _source = source;
            _sync = sync;
            _playerRoot = playerRoot;
            _cameraRoot = cameraRoot;
            _bodyLocalRotation = source.transform.localRotation;
            _bodyLocalPosition = source.transform.localPosition;
            NeckBehind = settings.NeckBehindCamera;
            NeckBelow = settings.NeckBelowCamera;
            MaxVerticalShift = settings.MaxVerticalShift;
            CrouchMaxVerticalShift = settings.CrouchMaxVerticalShift;
            LookDownBackShift = settings.LookDownBackShift;
            LookDownStart = settings.LookDownStartDegrees;
            LookDownEnd = settings.LookDownEndDegrees;
            CollapseNeckLookingDown = settings.CollapseNeckLookingDown;
            LookDownLean = settings.LookDownLean;
            CollapseHead = settings.CollapseHeadBone;
            ShadowPushFeet = settings.ShadowPushFeet;
            ShadowPushBody = settings.ShadowPushBody;
            ShadowRampStart = settings.ShadowRampStart;
            ShadowRampEnd = settings.ShadowRampEnd;
            LeanPerDegree = settings.LeanPerDegree;
            LeanMax = settings.LeanMaxDegrees;
            LeanStart = settings.LeanStartDegrees;
            _leanCap = LeanMax;
            FootIk = settings.FootIk;
            KneeForward = settings.KneeForward;
            _lookBodyWeight = settings.LookBodyWeight;
            _handBlendSeconds = settings.HandBlendSeconds;

            _animator = GetComponent<Animator>();
            if (_animator == null) _animator = gameObject.AddComponent<Animator>();
            _animator.avatar = source.Animator.avatar;
            _animator.runtimeAnimatorController = settings.Controller != null ? settings.Controller : source.Animator.runtimeAnimatorController;
            _animator.applyRootMotion = false;
            _animator.updateMode = AnimatorUpdateMode.Normal;
            _animator.enabled = false; // updated by hand in LateUpdate

            _head = _animator.GetBoneTransform(HumanBodyBones.Head);
            _neck = _animator.GetBoneTransform(HumanBodyBones.Neck);
            if (_neck == null) _neck = _head;
            if (_neck == null)
            {
                Debug.LogError("[FirstPersonBody] The model has no humanoid neck/head bone (avatar missing?).");
                return false;
            }

            _neckScale = _neck.localScale;
            if (_head != null) _headScale = _head.localScale;
            _rightShoulder = _animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
            _rightHand = _animator.GetBoneTransform(HumanBodyBones.RightHand);
            _leftHand = _animator.GetBoneTransform(HumanBodyBones.LeftHand);
            _chest = _animator.GetBoneTransform(HumanBodyBones.UpperChest);
            if (_chest == null) _chest = _animator.GetBoneTransform(HumanBodyBones.Chest);
            Transform elbow = _animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
            _leftShoulder = _animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            Transform leftElbow = _animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
            if (_rightShoulder == null || elbow == null || _rightHand == null || _leftHand == null || _leftShoulder == null || leftElbow == null)
            {
                Debug.LogError("[FirstPersonBody] The model lacks arm bones (avatar?).");
                return false;
            }
            _rightElbow = elbow;
            _leftElbow = leftElbow;
            _armLength = Vector3.Distance(_rightShoulder.position, elbow.position) + Vector3.Distance(elbow.position, _rightHand.position);
            _leftArmLength = Vector3.Distance(_leftShoulder.position, leftElbow.position) + Vector3.Distance(leftElbow.position, _leftHand.position);
            _player = playerRoot.GetComponent<PlayerComponentsContainer>();
            _swing = new FirstPersonArmSwing(_animator)
            {
                Gain = settings.SwingGain,
                RunLiftDegrees = settings.SwingRunLiftDegrees,
                HandHold = settings.SwingHandHold,
                WalkLiftDegrees = settings.SwingWalkLiftDegrees,
            };

            BuildMirrors(settings.HiddenRenderers);
            foreach (Renderer r in GetComponentsInChildren<Renderer>(true))
                if (string.Equals(r.name, ArmRendererName, System.StringComparison.OrdinalIgnoreCase)) _armObject = r.gameObject;
            _armBodyLayer = source.gameObject.layer;
            _overlayLayer = LayerMask.NameToLayer("HeldItem_Overlay");
            MirrorLooks();
            return true;
        }

        private void BuildMirrors(string[] hiddenNames)
        {
            var cloneByName = new Dictionary<string, Renderer>();
            foreach (Renderer r in GetComponentsInChildren<Renderer>(true))
            {
                r.shadowCastingMode = ShadowCastingMode.Off;
                r.receiveShadows = true;
                r.enabled = false; // until the first mirror
                // The camera sits at the neck: bounds from the bind pose would cull the arms/torso when looking down at them.
                if (r is SkinnedMeshRenderer skinned) skinned.updateWhenOffscreen = true;
                cloneByName.TryAdd(r.name, r);
            }

            var list = new List<Mirror>();
            foreach (Renderer src in _source.GetComponentsInChildren<Renderer>(true))
            {
                if (!cloneByName.TryGetValue(src.name, out Renderer clone)) continue;
                bool hidden = hiddenNames != null && System.Array.Exists(hiddenNames, n => string.Equals(n, src.name, System.StringComparison.OrdinalIgnoreCase));
                list.Add(new Mirror { Source = src, Clone = clone, Hidden = hidden });
            }
            _mirrors = list.ToArray();
            _block = new MaterialPropertyBlock();
        }

        /// <summary>CPU time of the clone's whole LateUpdate (Animator.Update, IK, mirror) in ms: last frame and a running average.</summary>
        public float CostMs { get; private set; }
        public float AverageCostMs { get; private set; }

        private void LateUpdate()
        {
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            UpdateBody();
            CostMs = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000f / System.Diagnostics.Stopwatch.Frequency;
            AverageCostMs = Mathf.Lerp(AverageCostMs, CostMs, 0.05f);
        }

        /// <summary>Enabled renderers of the clone and their skinned vertex count (status/perf numbers).</summary>
        public void CountRenderers(out int renderers, out int skinnedVertices)
        {
            renderers = skinnedVertices = 0;
            foreach (Renderer r in GetComponentsInChildren<Renderer>(false))
            {
                if (!r.enabled) continue;
                renderers++;
                if (r is SkinnedMeshRenderer skinned && skinned.sharedMesh != null) skinnedVertices += skinned.sharedMesh.vertexCount;
            }
        }

        private void UpdateBody()
        {
            if (_source == null || _sync == null || !_sync.IsLocalOwner || _cameraRoot == null) return;

            PlayerAnimNetState state = _sync.State;
            PlayerAnimatorParameters.Push(_animator, state, _source.MaxLocoSpeedMultiplier, _source.LocoCadence, _source.RunCadence, _source.ClimbClipMetersPerSecond,
                ref _seenJumpCounter, ref _seenThrowCounter, VelocityDampSeconds, Time.deltaTime);

            bool suppressed = ComputeSuppressed(out string reason);
            _suppressReason = reason;
            if (suppressed != _suppressed)
            {
                _suppressed = suppressed;
                _handWeight = _carryWeight = _stationWeight = _digWeight = 0f;
                _hasLastHand = false;
                _swing?.Reset();
                MirrorLooks(); // hide/show at once, not on the next retro tick
            }
            if (_suppressed)
            {
                PlayerAnimatorParameters.ResetTriggers(_animator);
                OwnerBodyShadow.Clear();
                return;
            }
            // Frozen (frost): the pose stops mid-stride like the networked body's, but the torso still follows the camera.
            _animator.speed = _source.IsFrozen ? 0f : 1f;

            if (!_hasNeck)
            {
                // Bind/first pose to learn the neck offset before the first placement.
                transform.SetPositionAndRotation(_playerRoot.TransformPoint(_bodyLocalPosition), _playerRoot.rotation * _bodyLocalRotation);
                _animator.Update(0f);
                MeasureNeck();
                _hasNeck = true;
            }

            Place();
            // Bones keep their scale between updates (humanoid clips don't animate it): restore before the pose, collapse after.
            _neck.localScale = _neckScale;
            if (_head != null) _head.localScale = _headScale;
            _animator.Update(Time.deltaTime);
            if (_neckCollapse > 0f) _neck.localScale = _neckScale * Mathf.Lerp(1f, 0.0001f, _neckCollapse);
            if (CollapseHead && _head != null) _head.localScale = _headScale * 0.0001f;
            ApplySwing(); // before the wrist goals below: they set exact world rotations on top
            // The IK goals turn the wrists directly (humanoid IK rotation twists them), around the IK'd wrist.
            if (_leftActionActive) _leftHand.rotation = Quaternion.Slerp(_leftHand.rotation, _leftActionRotation, _leftActionWeight);
            if (_handIkActive) _rightHand.rotation = Quaternion.Slerp(_rightHand.rotation, _handRotationGoal, _handWeight);
            PinItemHands();
            if (_carryIkActive)
            {
                _rightHand.rotation = Quaternion.Slerp(_rightHand.rotation, _carryRightRotation, _carryWeight);
                _leftHand.rotation = Quaternion.Slerp(_leftHand.rotation, _carryLeftRotation, _carryWeight);
            }
            MeasureNeck();
            PlayerAnimatorParameters.ResetTriggers(_animator);
            UpdateArmOverlay();

            if (RetroAnimationClock.Ticked) MirrorLooks();

            // Pocket items ride on the clone's hips/chest, smooth (PlayerBodyAnimator stands down while the clone is drawn).
            if (_visible) _source.FollowCloneBones(_animator);

            // The old body's shadow must not fall on this clone while it is drawn (see OwnerBodyShadow).
            if (_visible) OwnerBodyShadow.Set(_playerRoot.position.y, ShadowPushFeet, ShadowPushBody, ShadowRampStart, ShadowRampEnd);
            else OwnerBodyShadow.Clear();
        }

        /// <summary>
        /// After the Animator update and the wrist rotations: the item hand's wrist lands exactly on its goal (humanoid IK
        /// misses by a few cm, differently every step and turn, so the hand slid on the grip and the item seemed to turn on
        /// in it), and its fingers keep one pose (the walk/run clips flex them every step).
        /// </summary>
        private void PinItemHands()
        {
            _holdPullCm = 0f;
            if (_holdPinActive && _holdItem != null)
            {
                // Out of reach (looking up with a far hold offset, a long item): the hand cannot follow the grip, so the
                // item comes to the hand instead, measured from the FINAL shoulder (look-at moved it after OnAnimatorIK).
                // Only this frame's render pose moves: the item rewrites its local pose from scratch next LateUpdate.
                Vector3 shoulder = _rightShoulder.position;
                Vector3 reachable = shoulder + Vector3.ClampMagnitude(_holdWristRaw - shoulder, _armLength * _source.MaxReachFactor);
                Vector3 pull = (reachable - _holdWristRaw) * _handWeight;
                if (pull.sqrMagnitude > 1e-8f)
                {
                    _holdItem.transform.position += pull;
                    _holdPullCm = pull.magnitude * 100f;
                }
                _holdWristGoal = _holdWristRaw + pull;
            }
            if (_holdPinActive)
            {
                _holdPinMissCm = Vector3.Distance(_rightHand.position, _holdWristGoal) * 100f;
                PinArm(_rightShoulder, _rightElbow, _rightHand, _holdWristGoal, _handWeight);
                _swing?.PinFingers(left: false, _handWeight);
            }
            else _holdPinMissCm = 0f;
            // Station grips: the hands sit exactly on the device's handles (humanoid IK misses by cm, like the item hand).
            if (_rightStationGrip != null && _stationWeight > 0f)
            {
                PinStationHand(_rightShoulder, _rightElbow, _rightHand, _armLength, _rightStationGrip, left: false);
                if (_leftStationGrip != null)
                    PinStationHand(_leftShoulder, _leftElbow, _leftHand, _leftArmLength, _leftStationGrip, left: true);
            }
            if (_leftActionActive)
            {
                PinArm(_leftShoulder, _leftElbow, _leftHand, _leftActionWrist, _leftActionWeight);
                _swing?.PinFingers(left: true, _leftActionWeight);
            }
        }

        private Transform _leftStationGrip, _rightStationGrip;

        /// <summary>One hand onto its station grip after the Animator update: wrist turned like the networked IK, then pinned.</summary>
        private void PinStationHand(Transform shoulder, Transform elbow, Transform hand, float armLength, Transform grip, bool left)
        {
            hand.rotation = Quaternion.Slerp(hand.rotation, _source.GripWristRotation(grip, left),
                _stationWeight * _source.GripRotationWeight);
            PinArm(shoulder, elbow, hand, _source.GripWristPosition(shoulder, armLength, grip), _stationWeight);
            _swing?.PinFingers(left, _stationWeight);
        }

        /// <summary>
        /// Analytic two-bone solve: moves the wrist onto the goal keeping the current bend plane (the IK hint already set
        /// it) and the hand's world rotation. Goals beyond reach stop at the straight arm.
        /// </summary>
        private static void PinArm(Transform upper, Transform lower, Transform hand, Vector3 goal, float weight)
        {
            if (weight <= 0f) return;
            Vector3 a = upper.position, b = lower.position, c = hand.position;
            Vector3 t = Vector3.Lerp(c, goal, weight);
            if ((t - c).sqrMagnitude < 1e-8f) return;
            Quaternion handRotation = hand.rotation;
            float lab = (b - a).magnitude, lcb = (c - b).magnitude;
            float lat = Mathf.Clamp((t - a).magnitude, Mathf.Abs(lab - lcb) + 1e-4f, lab + lcb - 1e-4f);
            Vector3 ac = c - a, ab = b - a, at = t - a;
            Vector3 bend = Vector3.Cross(ac, ab);
            if (bend.sqrMagnitude > 1e-10f)
            {
                // Interior angles now and wanted (law of cosines), turned about the bend plane's normal.
                float acAb0 = Mathf.Acos(Mathf.Clamp(Vector3.Dot(ac.normalized, ab.normalized), -1f, 1f));
                float baBc0 = Mathf.Acos(Mathf.Clamp(Vector3.Dot((a - b).normalized, (c - b).normalized), -1f, 1f));
                float acAb1 = Mathf.Acos(Mathf.Clamp((lcb * lcb - lab * lab - lat * lat) / (-2f * lab * lat), -1f, 1f));
                float baBc1 = Mathf.Acos(Mathf.Clamp((lat * lat - lab * lab - lcb * lcb) / (-2f * lab * lcb), -1f, 1f));
                Vector3 axis = bend.normalized;
                lower.rotation = Quaternion.AngleAxis((baBc1 - baBc0) * Mathf.Rad2Deg, axis) * lower.rotation;
                upper.rotation = Quaternion.AngleAxis((acAb1 - acAb0) * Mathf.Rad2Deg, axis) * upper.rotation;
            }
            // Then swing the whole chain from the shoulder so the wrist direction meets the goal.
            Vector3 reached = hand.position - a;
            upper.rotation = Quaternion.FromToRotation(reached, at) * upper.rotation;
            hand.rotation = handRotation;
        }

        /// <summary>
        /// One generic rule instead of per-feature hooks: hidden while dead (corpse, death camera, ghost), while another
        /// system drives the view (spectate, death camera), and whenever the camera is not at the eye (device gun camera,
        /// sighting event, anything else that moves it off the head).
        /// </summary>
        private bool ComputeSuppressed(out string reason)
        {
            reason = "";
            if (_player == null) return false;
            PlayerHealth health = _player.Health;
            if (health != null && health.IsDead) { reason = "dead"; return true; }
            if (PlayerDeathCamera.IsActive) { reason = "death camera"; return true; }
            PlayerCameraController cam = _player.CameraController;
            if (cam != null && cam.ExternallyDriven) { reason = "external view"; return true; }
            Vector3 eye = _playerRoot.InverseTransformPoint(_cameraRoot.position);
            if (new Vector2(eye.x, eye.z).magnitude > MaxEyeOffsetHorizontal || eye.y < MinEyeHeight || eye.y > MaxEyeHeight)
            {
                reason = cam != null && cam.ViewOverride != null ? "view override away from the eye" : "camera away from the eye";
                return true;
            }
            return false;
        }

        // The eye stays within this of the feet column (headbob, crouch, ladder lean): beyond it the camera was moved off the head.
        private const float MaxEyeOffsetHorizontal = 0.5f;
        private const float MinEyeHeight = 0.3f;
        private const float MaxEyeHeight = 1.9f;

        private const string ArmRendererName = "Arm_right";

        private void UpdateArmOverlay()
        {
            if (_armObject == null || _overlayLayer < 0) return;
            HeldItemBase item = _handWeight > 0f ? _sync.ResolveHandItem() : null;
            if (item != _clipItem)
            {
                _clipItem = item;
                _clipDetector = item != null ? item.GetComponent<HeldItemClipDetector>() : null;
            }
            bool overlay = _clipDetector != null && _clipDetector.IsClipping;
            if (overlay == _armOverlaid) return;
            _armOverlaid = overlay;
            _armObject.layer = overlay ? _overlayLayer : _armBodyLayer;
        }

        private void OnDisable() => OwnerBodyShadow.Clear();

        private void OnDestroy() => OwnerBodyShadow.Clear();

        private void Place()
        {
            Quaternion rotation = _playerRoot.rotation * _bodyLocalRotation;
            Quaternion yaw = _playerRoot.rotation;
            float back = ComputeBackShift();
            // The look-down nod lowers the eye toward the chest; the body stays where the undropped eye puts it.
            Vector3 eye = _cameraRoot.position;
            PlayerCameraController cam = _player != null ? _player.CameraController : null;
            if (cam != null && _cameraRoot.parent != null) eye -= _cameraRoot.parent.TransformVector(cam.LookDownEyeOffset);
            Vector3 desiredNeck = eye + yaw * new Vector3(0f, -NeckBelow, -(NeckBehind + back));
            Vector3 position = desiredNeck - rotation * _neckInRoot;

            // Looking down leans the whole clone back about its feet (the chest turns up toward the view, the legs come forward);
            // the neck is then re-seated horizontally only, so the feet keep to the floor plane.
            float lean = ComputeLean();
            Quaternion leaned = rotation;
            if (lean > 0.01f)
            {
                leaned = Quaternion.AngleAxis(-lean, yaw * Vector3.right) * rotation;
                Vector3 leanedNeck = leaned * _neckInRoot;
                position.x = desiredNeck.x - leanedNeck.x;
                position.z = desiredNeck.z - leanedNeck.z;
            }

            float neutralY = _playerRoot.TransformPoint(_bodyLocalPosition).y;
            float eyeHeight = eye.y - _playerRoot.position.y;
            float crouch = Mathf.Clamp01(Mathf.InverseLerp(CrouchEyeHeightStanding, CrouchEyeHeightCrouched, eyeHeight));
            float maxShift = Mathf.Lerp(MaxVerticalShift, CrouchMaxVerticalShift, crouch);
            float shift = Mathf.Clamp(position.y - neutralY, -maxShift, maxShift);
            position.y = neutralY + shift;
            _rootShift = shift;
            transform.SetPositionAndRotation(position, leaned);
        }

        // Eye height above the feet (m) of a standing / crouched player: the crouch share of the vertical shift limit.
        private const float CrouchEyeHeightStanding = 1.2f;
        private const float CrouchEyeHeightCrouched = 0.8f;
        private const float BackShiftSpeed = 4f; // m/s

        /// <summary>
        /// Looking down moves the clone back so the view reaches the chest front, belly and feet (the neck sits right
        /// under the eye otherwise and the open collar fills the view). While a hand holds an item the shift is capped so
        /// the wrist goal stays within the arm's reach (the last frame's reach minus the shift it already contained).
        /// Also drives the neck collapse that hides the collar's inside.
        /// </summary>
        private float ComputeBackShift()
        {
            _lookDownDegrees = Mathf.Asin(Mathf.Clamp(-_cameraRoot.forward.y, -1f, 1f)) * Mathf.Rad2Deg;
            float t = Mathf.Clamp01(Mathf.InverseLerp(LookDownStart, Mathf.Max(LookDownStart + 0.01f, LookDownEnd), _lookDownDegrees));
            t = t * t * (3f - 2f * t);
            _lookDownT = t;
            float wanted = LookDownBackShift * t;
            float grip = Mathf.Max(_handWeight, _carryWeight);
            if (grip > 0f)
            {
                float free = Mathf.Max(0f, _armLength * _source.MaxReachFactor - (_reachNeeded - _appliedBack));
                wanted = Mathf.Lerp(wanted, Mathf.Min(wanted, free), grip);
            }
            _appliedBack = Mathf.MoveTowards(_appliedBack, wanted, BackShiftSpeed * Time.deltaTime);
            _neckCollapse = CollapseNeckLookingDown ? t : 0f;
            return _appliedBack;
        }

        private const float LeanSpeed = 90f; // deg/s
        // Blend-tree velocity damping (s): idle -> walk -> run eases instead of jumping poses (the clone is right under the eye).
        private const float VelocityDampSeconds = 0.15f;

        /// <summary>
        /// Lean-back angle (deg) of the clone for the current look-down: LeanPerDegree * (pitch - LeanStart), capped by LeanMax.
        /// While a hand holds/carries, the cap also drops as soon as the wrist goal is out of the arm's reach.
        /// </summary>
        private float ComputeLean()
        {
            float wanted = Mathf.Min(LeanMax, LeanPerDegree * Mathf.Max(0f, _lookDownDegrees - LeanStart));
            float grip = Mathf.Max(_handWeight, _carryWeight);
            float overshoot = _reachNeeded - _armLength * _source.MaxReachFactor;
            float capTarget = grip > 0f && overshoot > 0f ? 0f : LeanMax;
            _leanCap = Mathf.MoveTowards(_leanCap, capTarget, LeanSpeed * Time.deltaTime);
            wanted = Mathf.Min(wanted, Mathf.Lerp(LeanMax, _leanCap, grip));
            _appliedLean = Mathf.MoveTowards(_appliedLean, wanted, LeanSpeed * Time.deltaTime);
            return _appliedLean;
        }

        /// <summary>Exaggerated walk/run swing of the arms no IK holds (item hand, carry, station grips, dig, held action).</summary>
        private void ApplySwing()
        {
            if (_swing == null) return;
            PlayerAnimNetState state = _sync.State;
            Vector3 velocity = state.LocalVelocity;
            float speed = new Vector2(velocity.x, velocity.z).magnitude;
            bool climbing = state.Has(PlayerAnimNetState.StateFlags.Climbing);
            float bothBusy = Mathf.Max(_carryWeight, Mathf.Max(_stationWeight, _digWeight));
            float rightFree = climbing ? 0f : 1f - Mathf.Max(bothBusy, _handWeight);
            float leftFree = climbing ? 0f : 1f - Mathf.Max(bothBusy, _leftActionActive ? _leftActionWeight : 0f);
            // The hands' rest relation comes from the first idle frame with both arms free (the idle clip's relaxed hands).
            if (!_swing.HasRest && speed < 0.05f && !climbing && leftFree >= 1f && rightFree >= 1f &&
                state.Has(PlayerAnimNetState.StateFlags.Grounded))
                _swing.CaptureRest(_playerRoot);
            // Owner-only clone: the local controller is exact (the synced Grounded flag has a fall grace, the synced
            // velocity is horizontal only).
            PlayerController controller = _player != null ? _player.PlayerController : null;
            bool airborne = !climbing && controller != null && !controller.IsGrounded;
            float verticalSpeed = controller != null ? controller.Velocity.y : 0f;
            _swing.Apply(_playerRoot, speed, state.MoveState == PlayerMoveState.Running, airborne, verticalSpeed, leftFree, rightFree, Time.deltaTime);
        }

        private void MeasureNeck() => _neckInRoot = Quaternion.Inverse(transform.rotation) * (_neck.position - transform.position);

        // Gaze look-at: a small spine share only (head/eyes stay out, the head is hidden); the pitch comes from the real camera.
        private void OnAnimatorIK(int layerIndex)
        {
            if (_animator == null || layerIndex != _animator.layerCount - 1 || _cameraRoot == null) return;
            _animator.SetLookAtWeight(1f, Mathf.Lerp(_lookBodyWeight, LookDownLean, _lookDownT), 0f, 0f, 0.5f);
            _animator.SetLookAtPosition(_cameraRoot.position + _cameraRoot.forward * 5f);
            ApplyArms();
            ApplyFeet();
        }

        /// <summary>
        /// The clone is lowered to keep its neck under a low eye (crouch): the feet would sink into the floor. Humanoid foot IK
        /// pins each foot where the animation put it, raised back by the downward shift (never below the floor), and the knee
        /// hints point forward so the legs fold instead of pushing through. Weight grows with the lowering; off while climbing.
        /// </summary>
        private void ApplyFeet()
        {
            float lift = Mathf.Max(0f, -_rootShift);
            bool climbing = _sync.State.Has(PlayerAnimNetState.StateFlags.Climbing);
            float target = FootIk && !climbing ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.01f, 0.05f, lift)) : 0f;
            _footWeight = Mathf.MoveTowards(_footWeight, target, Time.deltaTime / 0.1f);
            _footLift = lift;
            if (_footWeight <= 0f)
            {
                ClearGoal(AvatarIKGoal.LeftFoot, AvatarIKHint.LeftKnee);
                ClearGoal(AvatarIKGoal.RightFoot, AvatarIKHint.RightKnee);
                return;
            }

            float floorY = _playerRoot.position.y;
            Vector3 forward = Vector3.ProjectOnPlane(_playerRoot.forward, Vector3.up).normalized;
            PinFoot(AvatarIKGoal.LeftFoot, AvatarIKHint.LeftKnee, lift, floorY, forward);
            PinFoot(AvatarIKGoal.RightFoot, AvatarIKHint.RightKnee, lift, floorY, forward);
        }

        private void PinFoot(AvatarIKGoal goal, AvatarIKHint hint, float lift, float floorY, Vector3 forward)
        {
            // The goal getters return the animated pose in this callback.
            Vector3 foot = _animator.GetIKPosition(goal);
            // The animated pose is leaned with the clone (look-down): height is judged in the unleaned frame, so the lean
            // swings the feet forward but never lifts them off the floor plane.
            Vector3 root = transform.position;
            Quaternion leanRotation = transform.rotation * Quaternion.Inverse(_playerRoot.rotation * _bodyLocalRotation);
            float unleanedY = (root + Quaternion.Inverse(leanRotation) * (foot - root)).y;
            foot.y = Mathf.Max(unleanedY + lift, floorY);
            _animator.SetIKPositionWeight(goal, _footWeight);
            _animator.SetIKPosition(goal, foot);
            _animator.SetIKRotationWeight(goal, _footWeight);
            _animator.SetIKRotation(goal, _animator.GetIKRotation(goal));
            Vector3 knee = _animator.GetIKHintPosition(hint) + forward * KneeForward;
            _animator.SetIKHintPositionWeight(hint, _footWeight);
            _animator.SetIKHintPosition(hint, knee);
        }

        /// <summary>
        /// Right hand on the grip of the viewmodel item (its live world pose, every frame), or both hands around a carried
        /// one. The hand/item relation is the observed body's: hand frame = item grip frame * inverse(in-hand rotation) *
        /// the hold's palm frame. Blends in and out by time, so a pocket swap or a drop never snaps the arm.
        /// </summary>
        private void ApplyArms()
        {
            _handIkActive = false;
            _carryIkActive = false;
            _leftActionActive = false;
            _holdPinActive = false;
            PlayerAnimNetState state = _sync.State;
            bool climbing = state.Has(PlayerAnimNetState.StateFlags.Climbing);
            float step = Time.deltaTime / Mathf.Max(0.01f, _handBlendSeconds);

            ClearGoal(AvatarIKGoal.RightHand, AvatarIKHint.RightElbow);
            ClearGoal(AvatarIKGoal.LeftHand, AvatarIKHint.LeftElbow);

            // Same order and solvers as the networked body: dig, then station grips, then the item hand.
            _digWeight = Mathf.MoveTowards(_digWeight, state.Has(PlayerAnimNetState.StateFlags.Digging) && !climbing ? 1f : 0f, step);
            if (_digWeight > 0f)
            {
                _handWeight = _carryWeight = _stationWeight = 0f;
                _hasLastHand = false;
                // The hands claw in front of the chest; the gaze stays with the real camera (the body bends with the view).
                _source.DigPose(_animator, transform, _head != null ? _head.position : transform.position + Vector3.up * 1.4f, _digWeight);
                _animator.SetLookAtPosition(_cameraRoot.position + _cameraRoot.forward * 5f);
                return;
            }

            IOperableStation station = OperableStations.FindOperatedBy(_sync.OwnerClientId);
            Transform leftGrip = null, rightGrip = null, leftElbowHint = null, rightElbowHint = null;
            bool grips = station != null && station.TryGetGrips(out leftGrip, out rightGrip) && rightGrip != null;
            if (grips) station.TryGetElbowHints(out leftElbowHint, out rightElbowHint);
            _stationWeight = grips ? Mathf.MoveTowards(_stationWeight, 1f, step) : 0f; // let go at once, like the networked body
            _leftStationGrip = grips ? leftGrip : null;
            _rightStationGrip = grips ? rightGrip : null;
            if (grips)
            {
                _handWeight = _carryWeight = 0f;
                _hasLastHand = false;
                _source.ReachBothGrips(_animator, transform, _stationWeight, _rightShoulder, _armLength, rightGrip,
                    _leftShoulder, _leftArmLength, leftGrip, rightElbowHint, leftElbowHint);
                return;
            }

            HeldItemBase item = _sync.ResolveHandItem();
            bool inHand = item != null && item.CurrentSlot.Value == HeldSlot.InHand && !climbing;
            bool carrying = inHand && state.Has(PlayerAnimNetState.StateFlags.Carrying);
            _handWeight = Mathf.MoveTowards(_handWeight, inHand && !carrying ? 1f : 0f, step);
            _carryWeight = Mathf.MoveTowards(_carryWeight, carrying ? 1f : 0f, step);

            if (_carryWeight > 0f && item != null) CarryHug(item);
            else if (_handWeight > 0f && inHand)
            {
                HoldInRightHand(item);
                ApplyActionLeftHand(item);
            }
            else if (_handWeight > 0f && _hasLastHand) FadeLastHand(); // thrown, pocketed, ladder: ease off the last grip, never chase the item
        }

        private void FadeLastHand()
        {
            _handRotationGoal = transform.rotation * _lastHandRotation;
            _handIkActive = true;
            _animator.SetIKPositionWeight(AvatarIKGoal.RightHand, _handWeight * _source.HandPositionWeight);
            _animator.SetIKPosition(AvatarIKGoal.RightHand, transform.TransformPoint(_lastWrist));
            _animator.SetIKHintPositionWeight(AvatarIKHint.RightElbow, _handWeight);
            _animator.SetIKHintPosition(AvatarIKHint.RightElbow, transform.TransformPoint(_lastElbowLocal));
        }

        private void ClearGoal(AvatarIKGoal goal, AvatarIKHint hint)
        {
            _animator.SetIKPositionWeight(goal, 0f);
            _animator.SetIKRotationWeight(goal, 0f);
            _animator.SetIKHintPositionWeight(hint, 0f);
        }

        private void HoldInRightHand(HeldItemBase item)
        {
            _source.GetGripWorld(item, out Vector3 gripPoint, out Quaternion gripFrame);
            item.GetHoldPose(out _, out Quaternion holdLocal);
            Vector3 elbowLocal = _source.ElbowHintLocal;
            Quaternion handTurn = Quaternion.identity;
            if (item.HeldAction != null && item.HeldAction.TryGetFirstPersonHand(elbowLocal, _source.LeftElbowHintLocal,
                    out HeldActionRunner.FirstPersonHand detail))
            {
                // The hand holds the pose the item had BEFORE its own shift/turn (it slides in the fingers).
                Transform itemTransform = item.transform;
                Quaternion undo = itemTransform.rotation * Quaternion.Inverse(detail.ItemTurn) * Quaternion.Inverse(itemTransform.rotation);
                Vector3 root = itemTransform.position;
                gripPoint = root - _cameraRoot.rotation * detail.ItemShift + undo * (gripPoint - root)
                    + _cameraRoot.rotation * detail.HandShift;
                gripFrame = undo * gripFrame;
                handTurn = detail.HandTurn;
                elbowLocal = detail.Elbow;
            }
            Quaternion handFrame = gripFrame * Quaternion.Inverse(holdLocal) * _source.HoldHandFrame * handTurn;
            Quaternion handRotation = handFrame * Quaternion.Inverse(_source.RightHandFrameInBone);
            Vector3 wrist = gripPoint - handRotation * _source.RightPalmFromWrist;
            Vector3 fromShoulder = wrist - _rightShoulder.position;
            _reachNeeded = fromShoulder.magnitude;
            _holdItem = item;
            _holdWristRaw = wrist;
            wrist = _rightShoulder.position + Vector3.ClampMagnitude(fromShoulder, _armLength * _source.MaxReachFactor);

            _handRotationGoal = handRotation;
            _handIkActive = true;
            _holdPinActive = true;
            _holdWristGoal = wrist;
            _lastWrist = transform.InverseTransformPoint(wrist);
            _lastHandRotation = Quaternion.Inverse(transform.rotation) * handRotation;
            _lastElbowLocal = elbowLocal;
            _hasLastHand = true;
            _animator.SetIKPositionWeight(AvatarIKGoal.RightHand, _handWeight * _source.HandPositionWeight);
            _animator.SetIKPosition(AvatarIKGoal.RightHand, wrist);
            _animator.SetIKHintPositionWeight(AvatarIKHint.RightElbow, _handWeight);
            _animator.SetIKHintPosition(AvatarIKHint.RightElbow, transform.TransformPoint(elbowLocal));
        }

        /// <summary>
        /// Left hand of the item's held action (the adrenalin self shot braces the syringe), resolved with the networked
        /// body's key math against THIS body's bones: the head anchor is the camera frame (the head bone with the look-down
        /// back shift undone), so the hand stays at the face when looking down. Clips without left-hand keys leave the arm on
        /// its animation.
        /// </summary>
        private void ApplyActionLeftHand(HeldItemBase item)
        {
            Quaternion yaw = _playerRoot.rotation;
            var anchors = new PlayerBodyAnimator.ActionAnchors
            {
                Root = transform,
                Body = transform.rotation,
                PitchDegrees = _lookDownDegrees,
                Shoulder = _rightShoulder.position,
                Chest = _chest != null ? _chest.position : _rightShoulder.position,
                HeadPosition = (_head != null ? _head.position : _neck.position) + yaw * new Vector3(0f, 0f, _appliedBack),
                HeadRotation = _cameraRoot.rotation,
            };
            if (item.HeldAction != null && item.HeldAction.TryGetFirstPersonHand(_source.ElbowHintLocal,
                    _source.LeftElbowHintLocal, out HeldActionRunner.FirstPersonHand fp) && fp.LeftOwned)
            {
                // First-person left keys (camera axes) replace the third-person ones for this clip.
                if (!fp.HasLeft) return;
                _source.SolveLeftGoal(_cameraRoot.TransformPoint(fp.LeftPalm), _cameraRoot.rotation * fp.LeftHand,
                    _leftShoulder.position, _leftArmLength, out Vector3 fpWrist, out Quaternion fpRotation);
                float fw = fp.LeftWeight * _handWeight;
                _leftActionActive = true;
                _leftActionWeight = fw;
                _leftActionRotation = fpRotation;
                _leftActionWrist = fpWrist;
                _animator.SetIKPositionWeight(AvatarIKGoal.LeftHand, fw * _source.HandPositionWeight);
                _animator.SetIKPosition(AvatarIKGoal.LeftHand, fpWrist);
                _animator.SetIKHintPositionWeight(AvatarIKHint.LeftElbow, fw);
                _animator.SetIKHintPosition(AvatarIKHint.LeftElbow, transform.TransformPoint(fp.LeftElbow));
                return;
            }
            if (!_source.TryActionLeftHand(item, anchors, _leftShoulder.position, _leftArmLength,
                    out Vector3 wrist, out Quaternion rotation, out Vector3 elbow, out float weight))
                return;

            float w = weight * _handWeight;
            _leftActionActive = true;
            _leftActionWeight = w;
            _leftActionRotation = rotation;
            _leftActionWrist = wrist;
            _animator.SetIKPositionWeight(AvatarIKGoal.LeftHand, w * _source.HandPositionWeight);
            _animator.SetIKPosition(AvatarIKGoal.LeftHand, wrist);
            _animator.SetIKHintPositionWeight(AvatarIKHint.LeftElbow, w);
            _animator.SetIKHintPosition(AvatarIKHint.LeftElbow, elbow);
        }

        private void CarryHug(HeldItemBase item)
        {
            Transform t = item.transform;
            _source.SolveCarryHug(item, t.position, t.rotation, transform.rotation, _rightShoulder.position, _chest != null,
                _chest != null ? _chest.position : default,
                out Vector3 rightWrist, out Vector3 leftWrist, out _carryRightRotation, out _carryLeftRotation);
            _reachNeeded = Mathf.Max((rightWrist - _rightShoulder.position).magnitude, (leftWrist - _leftShoulder.position).magnitude);
            _carryIkActive = true;

            Vector3 hint = _source.CarryElbowHintLocal;
            _animator.SetIKPositionWeight(AvatarIKGoal.RightHand, _carryWeight);
            _animator.SetIKPosition(AvatarIKGoal.RightHand, rightWrist);
            _animator.SetIKHintPositionWeight(AvatarIKHint.RightElbow, _carryWeight);
            _animator.SetIKHintPosition(AvatarIKHint.RightElbow, transform.TransformPoint(hint));
            _animator.SetIKPositionWeight(AvatarIKGoal.LeftHand, _carryWeight);
            _animator.SetIKPosition(AvatarIKGoal.LeftHand, leftWrist);
            _animator.SetIKHintPositionWeight(AvatarIKHint.LeftElbow, _carryWeight);
            _animator.SetIKHintPosition(AvatarIKHint.LeftElbow, transform.TransformPoint(new Vector3(-hint.x, hint.y, hint.z)));
        }

        // Renderers follow the networked body by name: its look scripts (appearance, frost, face, damage view) write there.
        private void MirrorLooks()
        {
            _visible = false;
            foreach (Mirror m in _mirrors)
            {
                if (m.Source == null || m.Clone == null) continue;
                m.Clone.enabled = !_suppressed && !m.Hidden && m.Source.enabled && m.Source.gameObject.activeInHierarchy;
                _visible |= m.Clone.enabled;

                m.Source.GetSharedMaterials(_materialsA);
                m.Clone.GetSharedMaterials(_materialsB);
                if (!SameMaterials(_materialsA, _materialsB)) m.Clone.sharedMaterials = _materialsA.ToArray();

                m.Source.GetPropertyBlock(_block);
                m.Clone.SetPropertyBlock(_block);
                for (int i = 0; i < _materialsA.Count; i++)
                {
                    m.Source.GetPropertyBlock(_block, i);
                    m.Clone.SetPropertyBlock(_block, i);
                }
            }
        }

        private static bool SameMaterials(List<Material> a, List<Material> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        private static void SetLayerRecursive(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            for (int i = 0; i < t.childCount; i++) SetLayerRecursive(t.GetChild(i), layer);
        }
    }
}
