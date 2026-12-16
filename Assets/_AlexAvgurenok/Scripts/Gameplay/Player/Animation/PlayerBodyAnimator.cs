using Avgurenok.API;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Serialization;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Animates the player model from PlayerAnimNetState. Lives on the model object next to the Animator.
    ///
    /// Retro stepping: the Animator is disabled and updated manually (Animator.Update) only on RetroAnimationClock
    /// ticks. IK (torso/head look, right hand to the item) runs inside that Update, so it steps too. Between ticks
    /// the pose holds while the body moves smoothly with the player root, PS1-style.
    ///
    /// Owner vs remote: the owner doesn't see its own body (ShadowsOnly) but it is animated the same so the shadow
    /// is alive. Remote bodies off-screen aren't updated at all.
    ///
    /// Held item on an observed body: the networked item pose is the owner's viewmodel (at the camera) and is ignored.
    /// The pose is built from the body instead: a point in front of the chest off the right shoulder, tilted with the
    /// gaze (damped and clamped, so looking up or down never throws the item out of reach or into the torso), the item's
    /// HandGrip on that point pointing where the player looks. The arm reaches it by position IK; the wrist is then
    /// turned directly (palm in, knuckles along the item; axes measured from the finger bones in bind pose, humanoid IK
    /// rotation twisted the wrist), and the item is placed so its grip sits in the palm. Held actions (a puff, a cut, a
    /// shot) move it from there (PlayerBodyAnimator.HeldAction.cs).
    /// </summary>
    [DefaultExecutionOrder(500)] // after camera(-2000) and HeldItemBase(0) so IK sees the final item pose
    [RequireComponent(typeof(Animator))]
    public partial class PlayerBodyAnimator : MonoBehaviour
    {
        [Header("References")]
        [SerializeField, RequiredValue] private PlayerAnimationSync _sync;
        [SerializeField, RequiredValue] private FrozenPlayerState _frozenState;
        [SerializeField, RequiredValue] private Animator _animator;

        /// <summary>Living body skeleton; PlayerCorpse copies the frozen corpse pose from it.</summary>
        public Animator Animator => _animator;

        [Header("Locomotion")]
        [Tooltip("Playback speed multiplier cap when the player is faster than the fastest clip in that direction. " +
                 "Only the forward sprint clip reaches run speed (6.7); strafe/diagonal/back runs top out at the jog ring " +
                 "(2.6), so a high cap (2.5) made the legs spin. 1 = never faster than authored (user call: a sped-up gait " +
                 "feels wrong, slowing is fine); above the clip speed the feet slide instead.")]
        [SerializeField] private float _maxLocoSpeedMultiplier = 1f;
        [Tooltip("Playback speed of walk/run/crouch clips while moving (1 = authored). Below 1 the legs step slower than " +
                 "the ground speed (feet slide), user-preferred over the clips' busy cadence. Footsteps/bob follow the legs.")]
        [SerializeField, Range(0.5f, 1f)] private float _locoCadence = 0.8f;
        [Tooltip("Same as Loco Cadence, while running (heavier, longer-looking stride).")]
        [SerializeField, Range(0.5f, 1f)] private float _runCadence = 0.7f;
        [Tooltip("Vertical speed (m/s) at which the ladder clip plays at its native speed.")]
        [SerializeField] private float _climbClipMetersPerSecond = 0.6f;
        [Tooltip("Blend-tree velocity damping (s, per 12 Hz tick): idle/walk/run changes ease over this instead of jumping poses. Light: observers also see the network delay. 0 = off.")]
        [SerializeField, Min(0f)] private float _velocityDampSeconds = 0.1f;

        [Header("Look: torso/neck/head follow the gaze")]
        [SerializeField, Range(0f, 1f)] private float _lookWeight = 1f;
        [SerializeField, Range(0f, 1f)] private float _lookBodyWeight = 0.35f;
        [SerializeField, Range(0f, 1f)] private float _lookHeadWeight = 0.9f;
        [Tooltip("0 = unclamped, 1 = head barely moves. Keeps the neck from twisting at extreme angles.")]
        [SerializeField, Range(0f, 1f)] private float _lookClampWeight = 0.5f;
        [SerializeField, Range(0f, 1f)] private float _lookWeightOnLadder = 0.3f;

        [Header("Right hand IK: holds the item")]
        [Tooltip("Item child with this name is the grip point. If missing, the item center plus the offset below is used.")]
        [SerializeField] private string _gripChildName = "HandGrip";
        [Tooltip("Grip point in the item's local axes when there is no HandGrip.")]
        [SerializeField] private Vector3 _defaultGripOffset = new(0f, -0.03f, -0.06f);
        [SerializeField, Range(0f, 1f)] private float _handPositionWeight = 1f;

        [Header("Held item pose on observed bodies (built from the body, not the viewmodel)")]
        [Tooltip("Grip point from the right shoulder in body axes at level gaze: inward, down, forward (m).")]
        [SerializeField] private Vector3 _holdFromShoulder = new(-0.12f, -0.2f, 0.34f);
        [Tooltip("Share of the gaze pitch the arm placement follows (the item itself always points along the full gaze).")]
        [SerializeField, Range(0f, 1f)] private float _holdPitchFollow = 0.7f;
        [Tooltip("Gaze pitch is clamped to this for the arm placement (deg): beyond it the arm would leave the body. The wrist turns the item the rest of the way.")]
        [SerializeField, Range(0f, 89f)] private float _holdPitchClamp = 55f;
        [Tooltip("Grip never comes closer than this in front of the chest bone (m, along the bent chest's forward): the hand stays out of the torso when looking down.")]
        [SerializeField, Min(0f)] private float _holdMinChestForward = 0.22f;
        [Tooltip("Hand frame while holding, in grip axes (Z = where the item points): knuckles direction.")]
        [SerializeField] private Vector3 _holdKnuckles = new(0.15f, 0.3f, 1f);
        [Tooltip("Hand frame while holding, in grip axes: where the palm faces (in, toward the body midline).")]
        [SerializeField] private Vector3 _holdPalm = new(-1f, 0f, 0f);
        [Tooltip("Palm point from the wrist toward the middle finger knuckle (share of that distance).")]
        [SerializeField, Range(0f, 1.2f)] private float _palmAlongFingers = 0.95f;
        [Tooltip("Palm point out of the palm surface (m): the grip sits in the fist, not in the bone.")]
        [SerializeField] private float _palmOut = 0.04f;
        [Tooltip("Flip if the palm faces out on this rig (the knuckle-line cross product sign depends on the skeleton). " +
                 "On for the Forgotten: checked from an observer, unflipped put the item on the back of the hand.")]
        [SerializeField] private bool _flipPalm = true;

        [Tooltip("Free hands are pinned to the clip's pose (before the look-at bends the spine): 1 = arms never swing through the body.")]
        [SerializeField, Range(0f, 1f)] private float _freeHandPin = 1f;

        [Header("Big items (Carrying) on observed bodies: hugged against the chest, both hands on the near face")]
        [Tooltip("Share of the gaze pitch a big item tilts by: carried things stay roughly level.")]
        [SerializeField, Range(0f, 1f)] private float _carryPitchFollow = 0.25f;
        [Tooltip("Gaze pitch is clamped to this for big items (deg).")]
        [SerializeField, Range(0f, 89f)] private float _carryPitchClamp = 35f;
        [Tooltip("Gap between the chest bone and the item's near face (m); the jacket front is ~0.1 ahead of the bone.")]
        [SerializeField, Min(0f)] private float _carryMinChestForward = 0.06f;
        [Tooltip("Item center height relative to the chest bone (m): below it, so the arms hang into the carry.")]
        [SerializeField] private float _carryHeightFromChest = -0.12f;
        [Tooltip("Palms press this far outside the item's side faces (m): the hand rests on the surface, not in it.")]
        [SerializeField] private float _carryHandInset = 0.03f;
        [Tooltip("The arms wrap at most this far either side of the body's center line (m); wider items are hugged at the near corners.")]
        [SerializeField, Min(0.1f)] private float _carryHugHalfWidth = 0.42f;
        [Tooltip("Hug height relative to the chest bone (m), kept inside the item's height.")]
        [SerializeField] private float _carryHugHeight = -0.15f;
        [Tooltip("Palms face in toward the item, turned up by this much (deg): 0 = flat on the sides, 90 = palms up underneath.")]
        [SerializeField, Range(0f, 90f)] private float _carryPalmUp = 45f;
        [Tooltip("Elbow hints while carrying, body local axes; X is mirrored for the left arm. Wide and out: a hug.")]
        [SerializeField] private Vector3 _carryElbowHintLocal = new(0.75f, 1.05f, 0.05f);

        [Header("Held actions")]
        [Tooltip("How much a Head-anchored action pose (item, hand, elbow) turns with the head bone relative to a level gaze. 1 = rides the head exactly.")]
        [SerializeField, Range(0f, 1.5f), FormerlySerializedAs("_mouthHeadFollow")] private float _headAnchorFollow = 1f;

        [Header("Mouth (TryGetMouth: exhales, breath, items at the lips)")]
        [Tooltip("Lips from the head bone, body axes (m). The head bone sits at the neck base: lips are above it.")]
        [SerializeField] private Vector3 _mouthFromHead = new(0f, 0.1f, 0.13f);
        [Tooltip("First person: mouth from the camera, camera axes (m); a little ahead of the real lips, so it reads in view.")]
        [SerializeField] private Vector3 _mouthFromEye = new(0f, -0.09f, 0.2f);
        [Tooltip("Hand IK weight change per retro step: 0.5 means the hand reaches the item over 2 steps instead of snapping.")]
        [SerializeField, Range(0.05f, 1f)] private float _handBlendPerStep = 0.5f;
        [Tooltip("Elbow hint in body local axes: right, down, slightly back.")]
        [SerializeField] private Vector3 _elbowHintLocal = new(0.45f, 0.9f, -0.2f);
        [Tooltip("Fraction of arm length the IK target is clamped to: a fully straight IK arm looks dislocated.")]
        [SerializeField, Range(0.5f, 1f)] private float _maxReach = 0.95f;

        [Header("Both hands IK: operating a device (IOperableStation grips)")]
        [Tooltip("Left elbow hint in body local axes: left, down, slightly back.")]
        [SerializeField] private Vector3 _leftElbowHintLocal = new(-0.45f, 0.9f, -0.2f);
        [SerializeField, Range(0f, 1f)] private float _gripRotationWeight = 0.6f;
        [Tooltip("Wrist rotation relative to each grip transform (degrees), right hand. The left hand mirrors it.")]
        [SerializeField] private Vector3 _stationGripEuler = new(0f, 0f, 90f);

        [Header("Digging (clearing a track blockage by hand): procedural two-hand scoop")]
        [Tooltip("Scoop cycles per second; hands alternate. Stepped by the retro clock like everything else.")]
        [SerializeField, Min(0.1f)] private float _digCyclesPerSecond = 1.1f;
        [Tooltip("Gaze pitch while digging, degrees down: bends the chest and head toward the heap.")]
        [SerializeField, Range(0f, 80f)] private float _digLookPitch = 50f;
        [Tooltip("Hand path in body local axes: center of the scoop loop.")]
        [SerializeField] private Vector3 _digHandCenter = new(0.18f, 0.75f, 0.55f);
        [Tooltip("Hand path radius: forward/back and up/down of the scoop loop.")]
        [SerializeField] private Vector2 _digHandRadius = new(0.22f, 0.32f);

        [Header("Hat")]
        [Tooltip("Hat anchor (HatAnchor). On ALL clients, owner included, follows the head bone pose (without its ×100 scale) so the hat sits on the same bone everywhere.")]
        [SerializeField] private Transform _hatAnchor;
        [Tooltip("Crown of the head relative to the head bone, in METERS and body axes (head upright). Tweakable in Play Mode.")]
        [SerializeField] private Vector3 _hatAnchorOffsetFromHead = new(0f, 0.21f, -0.07f);

        [Header("Bone anchors (pockets)")]
        [Tooltip("Anchors that ride a bone on every retro tick. Their authored pose relative to the bone in bind pose is kept. Visual only: not network-synced beyond the animation state.")]
        [SerializeField] private BoneAnchor[] _boneAnchors = System.Array.Empty<BoneAnchor>();
        [Tooltip("Observer-side ear mount (flashlight) by the right ear. Must also be in Bone anchors, on Head.")]
        [SerializeField] private Transform _earAnchor;

        public Transform EarAnchor => _earAnchor;

        /// <summary>Head bone of the living body (null before Awake or without a humanoid rig). Steps with the retro clock.</summary>
        public Transform HeadBone => _head;

        /// <summary>
        /// Mouth point and facing for exhales, breath and items at the lips. firstPersonEye (the local player's camera)
        /// puts it a little ahead of the real lips so an exhale reads in front of the view; otherwise the head bone.
        /// Use PlayerComponentsContainer.TryGetMouth, which picks the eye.
        /// </summary>
        public bool TryGetMouth(Transform firstPersonEye, out Vector3 mouth, out Vector3 forward)
        {
            if (firstPersonEye != null)
            {
                mouth = firstPersonEye.TransformPoint(_mouthFromEye);
                forward = firstPersonEye.forward;
                return true;
            }
            if (_head == null)
            {
                mouth = forward = default;
                return false;
            }
            mouth = _head.position + transform.rotation * _mouthFromHead;
            forward = transform.forward;
            return true;
        }

        [System.Serializable]
        private struct BoneAnchor
        {
            public Transform Anchor;
            public HumanBodyBones Bone;
            [System.NonSerialized] public Transform BoneTransform;
            [System.NonSerialized] public Quaternion BoneToBodyAxes;
            [System.NonSerialized] public Vector3 OffsetInBodyAxes;
            [System.NonSerialized] public Quaternion RotationInBodyAxes;
            [System.NonSerialized] public bool HasTarget;
            [System.NonSerialized] public Vector3 PrevLocalPos, NextLocalPos;
            [System.NonSerialized] public Quaternion PrevLocalRot, NextLocalRot;
        }

        private Renderer[] _renderers;
        private Transform _head;
        private Transform _rightShoulder;
        private Transform _rightHand;
        private float _rightArmLength;
        private Transform _leftShoulder;
        private float _leftArmLength;
        private float _stationWeight;
        private bool _animatedThisFrame;
        private bool _handIkActive;
        private Vector3 _handGoal;            // grip (palm) target this tick
        private Quaternion _handRotationGoal; // hand bone rotation applied after the animator update
        // Head bone after the last animator update (look-at applied), in body axes; OnAnimatorIK only sees it without look-at.
        private Quaternion _finalHeadInBody;
        private Vector3 _finalHeadLocal;
        private bool _hasFinalHead;
        // Same for the shoulder and chest: the look-at bends the spine after OnAnimatorIK reads them.
        private Vector3 _finalShoulderLocal;
        private Vector3 _finalChestLocal;
        private Quaternion _finalChestInBody;
        private Transform _chest;
        // Big item carried on an observed body.
        private const int HugSamples = 12;
        private Quaternion _carryRightRotation, _carryLeftRotation;
        private Quaternion _leftHandFrameInBone;
        private Vector3 _leftPalmFromWrist;
        private Transform _leftHand;
        private Collider[] _itemColliders;
        private Matrix4x4[] _colliderInItem;
        private bool _carryIkActive;
        private float _carryWeight;
        private HeldItemBase _boundsItem;
        private Vector3 _boundsMin, _boundsMax; // item-local, unscaled
        private Vector3 _remoteItemPosition;
        private Quaternion _remoteItemRotation;
        private Vector3 _palmFromWrist;       // hand-bone axes, meters (bind pose)
        private Quaternion _handFrameInBone;  // LookRotation(knuckles, palm) expressed in hand-bone axes
        private bool _ownershipApplied;
        private PlayerAnimNetState _state;
        private int _seenJumpCounter = -1;
        private int _seenThrowCounter = -1;
        private float _handWeight;

        private HeldItemBase _gripItem;
        private Transform _gripTransform;
        private bool _gripIsExplicit;

        private HeldItemBase _holdItem;
        private RetroPoseHold _itemHold;

        // Head-bone-axes → body-axes rotation captured in bind pose: the FBX bone needn't face the body's forward
        // (on Forgotten it is tilted ~1.8°).
        private Quaternion _headToBodyAxes = Quaternion.identity;

        private void Awake()
        {
            _renderers = GetComponentsInChildren<Renderer>(true);
            CarriedGearShadows.TagRenderers(_renderers);
            // Bind-pose bounds cull raised/IK'd arms when a camera stands right next to the body (the arm box leaves the
            // frustum while its pixels are still on screen): recompute them from the live pose, like the first-person clone.
            foreach (Renderer r in _renderers)
                if (r is SkinnedMeshRenderer skinned) skinned.updateWhenOffscreen = true;
            _head = _animator.GetBoneTransform(HumanBodyBones.Head);
            _chest = _animator.GetBoneTransform(HumanBodyBones.UpperChest);
            if (_chest == null) _chest = _animator.GetBoneTransform(HumanBodyBones.Chest);
            _rightShoulder = _animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
            _rightHand = _animator.GetBoneTransform(HumanBodyBones.RightHand);
            Transform elbow = _animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
            _rightArmLength = Vector3.Distance(_rightShoulder.position, elbow.position)
                            + Vector3.Distance(elbow.position, _rightHand.position);
            _leftShoulder = _animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            Transform leftElbow = _animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
            Transform leftHand = _animator.GetBoneTransform(HumanBodyBones.LeftHand);
            _leftArmLength = Vector3.Distance(_leftShoulder.position, leftElbow.position)
                           + Vector3.Distance(leftElbow.position, leftHand.position);

            // Manual update: we call Update(dt) ourselves only on retro ticks.
            _animator.enabled = false;

            InitHatAnchor();
            InitBoneAnchors();
            InitHandFrame();
        }

        private void LateUpdate()
        {
            if (!_sync.IsSpawned) return;
            if (!_ownershipApplied) ApplyOwnership();

            bool ticked = RetroAnimationClock.Ticked;
            bool isOwner = _sync.IsLocalOwner;
            _animatedThisFrame = false;

            // Frozen means the pose just stops updating, mid-stride.
            if (ticked && !_frozenState.IsFrozen && (isOwner || IsAnyRendererVisible()))
            {
                _animatedThisFrame = true;
                _state = _sync.State;
                PushParameters(_state);
                _animator.Update(RetroAnimationClock.StepDeltaTime);
                // Humanoid IK rotation twisted the wrist: the hand bone is turned directly, around the IK'd wrist.
                if (_handIkActive) _rightHand.rotation = Quaternion.Slerp(_rightHand.rotation, _handRotationGoal, _handWeight);
                TurnActionLeftHand();
                if (_carryIkActive)
                {
                    _rightHand.rotation = Quaternion.Slerp(_rightHand.rotation, _carryRightRotation, _carryWeight);
                    _leftHand.rotation = Quaternion.Slerp(_leftHand.rotation, _carryLeftRotation, _carryWeight);
                }
                if (_head != null)
                {
                    _finalHeadInBody = Quaternion.Inverse(transform.rotation) * _head.rotation;
                    _finalHeadLocal = transform.InverseTransformPoint(_head.position);
                    _finalShoulderLocal = transform.InverseTransformPoint(_rightShoulder.position);
                    if (_chest != null)
                    {
                        _finalChestLocal = transform.InverseTransformPoint(_chest.position);
                        _finalChestInBody = Quaternion.Inverse(transform.rotation) * _chest.rotation;
                    }
                    _hasFinalHead = true;
                }

                // An unconsumed trigger (jump while on a ladder) must not fire a second later.
                PlayerAnimatorParameters.ResetTriggers(_animator);

                // The head moves relative to the body only here; between ticks the anchor rides along as a child of Body.
                FollowHeadWithHatAnchor();
                FollowBonesWithAnchors(smooth: isOwner);
            }

            // Pocket items: owner sees them smooth (playtest feedback), observers keep the retro step.
            // With the first-person clone drawn they follow ITS bones instead (FirstPersonBody, every frame).
            if (isOwner && !_frozenState.IsFrozen && !PocketsFollowClone) BlendAnchorsSmooth();

            // On the owner the item is a viewmodel stepped by HeldItemBase itself.
            if (!isOwner) HoldRemoteItem(ticked);
        }

        private void PushParameters(in PlayerAnimNetState state) =>
            PlayerAnimatorParameters.Push(_animator, state, _maxLocoSpeedMultiplier, _locoCadence, _runCadence, _climbClipMetersPerSecond,
                ref _seenJumpCounter, ref _seenThrowCounter, _velocityDampSeconds, RetroAnimationClock.StepDeltaTime);

        // IK Pass is enabled on the LAST layer (UpperBody) so IK applies to the final pose and the override layer
        // doesn't wipe the torso lean.

        private void OnAnimatorIK(int layerIndex)
        {
            if (layerIndex != _animator.layerCount - 1) return;

            bool climbing = _state.Has(PlayerAnimNetState.StateFlags.Climbing);
            _hadActionLeft = _actionLeftActive;
            _actionLeftActive = false;
            ApplyLook(climbing);
            if (ApplyDig(climbing)) return;
            if (ApplyStationGrips()) return;
            ApplyRightHand(climbing);
        }

        /// <summary>
        /// Both hands on the grips of the device this player operates (found by owner client id, so remote bodies need
        /// no extra net state). Blends in over retro steps like the item hand. True while the grips own the hands.
        /// </summary>
        private bool ApplyStationGrips()
        {
            IOperableStation station = OperableStations.FindOperatedBy(_sync.OwnerClientId);
            Transform left = null, right = null, leftElbow = null, rightElbow = null;
            bool wantGrips = station != null && station.TryGetGrips(out left, out right) && right != null;
            if (wantGrips) station.TryGetElbowHints(out leftElbow, out rightElbow);

            if (!wantGrips)
            {
                // Let go at once: the right hand returns to the item rig, which blends in on its own.
                _stationWeight = 0f;
                _animator.SetIKPositionWeight(AvatarIKGoal.LeftHand, 0f);
                _animator.SetIKRotationWeight(AvatarIKGoal.LeftHand, 0f);
                _animator.SetIKHintPositionWeight(AvatarIKHint.LeftElbow, 0f);
                return false;
            }
            _stationWeight = Mathf.MoveTowards(_stationWeight, 1f, _handBlendPerStep);

            _handWeight = 0f;
            _handIkActive = false;
            _carryIkActive = false;
            _carryWeight = 0f;
            ReachBothGrips(_animator, transform, _stationWeight, _rightShoulder, _rightArmLength, right,
                _leftShoulder, _leftArmLength, left, rightElbow, leftElbow);
            return true;
        }

        /// <summary>
        /// Both hands to the station grips on any rig (this body's Animator, or the first-person clone's). Elbow hints are
        /// the device's (IOperableStation.TryGetElbowHints) or, when null, the body's generic ones. No left grip = a
        /// one-handed device: the left arm stays on its clip.
        /// </summary>
        internal void ReachBothGrips(Animator animator, Transform body, float weight, Transform rightShoulder, float rightArmLength,
            Transform rightGrip, Transform leftShoulder, float leftArmLength, Transform leftGrip, Transform rightElbowHint,
            Transform leftElbowHint)
        {
            ReachGrip(animator, AvatarIKGoal.RightHand, AvatarIKHint.RightElbow, rightShoulder, rightArmLength, rightGrip,
                GripWristRotation(rightGrip, left: false),
                rightElbowHint != null ? rightElbowHint.position : body.TransformPoint(_elbowHintLocal), weight);
            if (leftGrip == null)
            {
                animator.SetIKPositionWeight(AvatarIKGoal.LeftHand, 0f);
                animator.SetIKRotationWeight(AvatarIKGoal.LeftHand, 0f);
                animator.SetIKHintPositionWeight(AvatarIKHint.LeftElbow, 0f);
                return;
            }
            ReachGrip(animator, AvatarIKGoal.LeftHand, AvatarIKHint.LeftElbow, leftShoulder, leftArmLength, leftGrip,
                GripWristRotation(leftGrip, left: true),
                leftElbowHint != null ? leftElbowHint.position : body.TransformPoint(_leftElbowHintLocal), weight);
        }

        /// <summary>Wrist goal for a grip: the grip point pulled into reach of the shoulder.</summary>
        internal Vector3 GripWristPosition(Transform shoulder, float armLength, Transform grip) =>
            shoulder.position + Vector3.ClampMagnitude(grip.position - shoulder.position, armLength * _maxReach);

        /// <summary>Wrist rotation goal for a grip: the grip's pose times the shared hand offset, mirrored for the left hand.</summary>
        internal Quaternion GripWristRotation(Transform grip, bool left) => grip.rotation * (left
            ? Quaternion.Euler(_stationGripEuler.x, -_stationGripEuler.y, -_stationGripEuler.z)
            : Quaternion.Euler(_stationGripEuler));

        /// <summary>Share of the grip rotation the wrist takes (the rest stays with the clip).</summary>
        internal float GripRotationWeight => _gripRotationWeight;

        private void ReachGrip(Animator animator, AvatarIKGoal goal, AvatarIKHint hint, Transform shoulder, float armLength,
            Transform grip, Quaternion wristRotation, Vector3 elbowHint, float weight)
        {
            animator.SetIKPositionWeight(goal, weight * _handPositionWeight);
            animator.SetIKRotationWeight(goal, weight * _gripRotationWeight);
            animator.SetIKPosition(goal, GripWristPosition(shoulder, armLength, grip));
            animator.SetIKRotation(goal, wristRotation);
            animator.SetIKHintPositionWeight(hint, weight);
            animator.SetIKHintPosition(hint, elbowHint);
        }

        /// <summary>
        /// Digging flag: both hands claw a loop in front of the chest in turn, the gaze bends down to the heap. Pure function
        /// of the clock and the replicated flag, so every peer shows the same motion. True while it owns the arms.
        /// </summary>
        private bool ApplyDig(bool climbing)
        {
            bool want = _state.Has(PlayerAnimNetState.StateFlags.Digging) && !climbing;
            _digWeight = Mathf.MoveTowards(_digWeight, want ? 1f : 0f, _handBlendPerStep);
            if (_digWeight <= 0f) return false;

            _handIkActive = false;
            _carryIkActive = false;
            _handWeight = 0f;
            _carryWeight = 0f;

            Vector3 origin = _head != null ? _head.position : transform.position + Vector3.up * 1.4f;
            DigPose(_animator, transform, origin, _digWeight);
            return true;
        }

        /// <summary>The dig motion (gaze down to the heap, both hands clawing in turn) on any rig: this body or the clone.</summary>
        internal void DigPose(Animator animator, Transform body, Vector3 lookOrigin, float weight)
        {
            Vector3 down = Quaternion.AngleAxis(_digLookPitch, body.right) * body.forward;
            animator.SetLookAtPosition(lookOrigin + down * 5f);

            float phase = Time.time * _digCyclesPerSecond * Mathf.PI * 2f;
            DigHand(animator, body, AvatarIKGoal.RightHand, AvatarIKHint.RightElbow, phase, 1f, _elbowHintLocal, weight);
            DigHand(animator, body, AvatarIKGoal.LeftHand, AvatarIKHint.LeftElbow, phase + Mathf.PI, -1f, _leftElbowHintLocal, weight);
        }

        private void DigHand(Animator animator, Transform body, AvatarIKGoal goal, AvatarIKHint hint, float phase, float side,
            Vector3 elbowHintLocal, float weight)
        {
            // Forward-down stroke, then back up: a loop in the body's forward/up plane.
            var local = new Vector3(_digHandCenter.x * side,
                _digHandCenter.y + Mathf.Sin(phase) * _digHandRadius.y,
                _digHandCenter.z + Mathf.Cos(phase) * _digHandRadius.x);
            animator.SetIKPositionWeight(goal, weight * _handPositionWeight);
            animator.SetIKRotationWeight(goal, 0f);
            animator.SetIKPosition(goal, body.TransformPoint(local));
            animator.SetIKHintPositionWeight(hint, weight);
            animator.SetIKHintPosition(hint, body.TransformPoint(elbowHintLocal));
        }

        private float _digWeight;

        private void ApplyLook(bool climbing)
        {
            Vector3 lookDirection = Quaternion.AngleAxis(_state.Pitch, transform.right) * transform.forward;
            Vector3 origin = _head != null ? _head.position : transform.position + Vector3.up * 1.4f;

            _animator.SetLookAtWeight(climbing ? _lookWeightOnLadder : _lookWeight,
                _lookBodyWeight, _lookHeadWeight, 0f, _lookClampWeight);
            _animator.SetLookAtPosition(origin + lookDirection * 5f);
        }

        /// <summary>
        /// Big item: placed from the eyes by its own authored hold offset under a damped, clamped pitch, kept in front of
        /// the bent chest, both hands on its side faces (mesh bounds: no per-item setup). True while it owns the arms.
        /// </summary>
        private bool ApplyCarry(bool climbing)
        {
            HeldItemBase item = _sync.ResolveHandItem();
            bool want = item != null && item.CurrentSlot.Value == HeldSlot.InHand && !climbing
                     && _state.Has(PlayerAnimNetState.StateFlags.Carrying) && _head != null;
            _carryWeight = Mathf.MoveTowards(_carryWeight, want ? 1f : 0f, _handBlendPerStep);
            _carryIkActive = false;
            if (!want || _carryWeight <= 0f)
            {
                PinFreeHand(AvatarIKGoal.LeftHand, AvatarIKHint.LeftElbow, HumanBodyBones.LeftHand, HumanBodyBones.LeftLowerArm);
                return false;
            }

            ComputeCarryPose(item, _state.Pitch, out Vector3 position, out Quaternion rotation);
            _remoteItemPosition = position;
            _remoteItemRotation = rotation;
            _carryIkActive = true;

            Vector3 chestPoint = _hasFinalHead && _chest != null ? transform.TransformPoint(_finalChestLocal) : default;
            SolveCarryHug(item, position, rotation, transform.rotation, ShoulderPosition(), _hasFinalHead && _chest != null, chestPoint,
                out Vector3 rightWrist, out Vector3 leftWrist, out _carryRightRotation, out _carryLeftRotation);

            _handWeight = 0f;
            _handIkActive = false;
            _animator.SetIKPositionWeight(AvatarIKGoal.RightHand, _carryWeight);
            _animator.SetIKRotationWeight(AvatarIKGoal.RightHand, 0f);
            _animator.SetIKPosition(AvatarIKGoal.RightHand, rightWrist);
            _animator.SetIKHintPositionWeight(AvatarIKHint.RightElbow, _carryWeight);
            _animator.SetIKHintPosition(AvatarIKHint.RightElbow, transform.TransformPoint(_carryElbowHintLocal));
            _animator.SetIKPositionWeight(AvatarIKGoal.LeftHand, _carryWeight);
            _animator.SetIKRotationWeight(AvatarIKGoal.LeftHand, 0f);
            _animator.SetIKPosition(AvatarIKGoal.LeftHand, leftWrist);
            _animator.SetIKHintPositionWeight(AvatarIKHint.LeftElbow, _carryWeight);
            _animator.SetIKHintPosition(AvatarIKHint.LeftElbow, transform.TransformPoint(new Vector3(-_carryElbowHintLocal.x, _carryElbowHintLocal.y, _carryElbowHintLocal.z)));
            return true;
        }

        /// <summary>
        /// Both hands on a big item at the given pose, for a body with the given heading, shoulder and chest. Wrist goals and
        /// the hand bones' world rotations. Shared by the observed body (item placed from the body) and the first-person
        /// clone (item is the viewmodel).
        /// </summary>
        internal void SolveCarryHug(HeldItemBase item, Vector3 position, Quaternion rotation, Quaternion bodyRotation,
            Vector3 shoulder, bool hasChest, Vector3 chestPoint,
            out Vector3 rightWrist, out Vector3 leftWrist, out Quaternion rightHandRotation, out Quaternion leftHandRotation)
        {
            ResolveBounds(item);
            // A wide hug: the hands wrap around the item's footprint (an ellipse through its sides and near face) as far
            // as the arms reach: a narrow item is held by its sides, a wide one around its near rounded side.
            Vector3 scale = item.transform.lossyScale;
            Vector3 center = position + rotation * Vector3.Scale(scale, (_boundsMin + _boundsMax) * 0.5f);
            Vector3 half = Vector3.Scale(scale, (_boundsMax - _boundsMin) * 0.5f);
            // Hug height follows the chest (the arms are short), kept inside the item's height.
            float halfUp = HalfAlong(rotation, half, Vector3.up);
            Vector3 chestNow = hasChest ? chestPoint : center;
            float hugY = Mathf.Clamp(chestNow.y + _carryHugHeight, center.y - halfUp * 0.3f, center.y + halfUp * 0.3f);
            center.y = hugY;
            Vector3 forward = bodyRotation * Vector3.forward, side = bodyRotation * Vector3.right;
            float halfSide = Mathf.Max(0.01f, HalfAlong(rotation, half, side));
            float halfDepth = HalfAlong(rotation, half, forward);
            // Palms face in toward the item and up by _carryPalmUp (a safe underhand hug); knuckles forward.
            Vector3 rightPalm = Vector3.Slerp(-side, Vector3.up, _carryPalmUp / 90f);
            Vector3 leftPalm = Vector3.Slerp(side, Vector3.up, _carryPalmUp / 90f);
            // Walk the footprint from the side toward the near face; each point is snapped onto the item's colliders
            // (a point inside leaves straight down: the hands support it from below). The first contact the arm
            // reaches is the hug; if none, the one closest to the shoulder.
            float reach = _rightArmLength * _maxReach + _palmFromWrist.magnitude;
            Vector3 right = center, offset = Vector3.zero;
            float bestGap = float.MaxValue;
            for (int i = 0; i <= HugSamples; i++)
            {
                float angle = Mathf.Lerp(0f, 90f, i / (float)HugSamples) * Mathf.Deg2Rad; // 0 = side, 90 = near face
                float lateral = Mathf.Min(Mathf.Cos(angle), _carryHugHalfWidth / halfSide);
                float aft = Mathf.Sqrt(Mathf.Max(0f, 1f - lateral * lateral));
                Vector3 onRight = side * (halfSide * lateral) - forward * (halfDepth * aft);
                Vector3 outRight = (side * lateral - forward * aft).normalized * _carryHandInset;
                Vector3 contact = SnapToItem(item, position, rotation, center + onRight + outRight, Vector3.down);
                float gap = Vector3.Distance(contact, shoulder) - reach;
                if (gap < bestGap) { bestGap = gap; right = contact; offset = contact - center; }
                if (gap <= 0f) break;
            }
            Vector3 left = SnapToItem(item, position, rotation, center + Vector3.Reflect(offset, side), Vector3.down);
            Quaternion rightFrame = Quaternion.LookRotation(forward, rightPalm);
            Quaternion leftFrame = Quaternion.LookRotation(forward, leftPalm);
            rightHandRotation = rightFrame * Quaternion.Inverse(_handFrameInBone);
            leftHandRotation = leftFrame * Quaternion.Inverse(_leftHandFrameInBone);
            rightWrist = right - rightHandRotation * _palmFromWrist;
            leftWrist = left - leftHandRotation * _leftPalmFromWrist;
        }

        /// <summary>Big item pose from the body for a given gaze pitch; also refreshes the item's mesh bounds.</summary>
        private void ComputeCarryPose(HeldItemBase item, float gazePitch, out Vector3 position, out Quaternion rotation)
        {
            ResolveBounds(item);
            Quaternion body = transform.rotation;
            // Upright as authored, turned with the body, tilted a little with the gaze. The first-person offset frames
            // the item for the camera (far out, low), so the body hugs it against the chest instead.
            float pitch = Mathf.Clamp(gazePitch, -_carryPitchClamp, _carryPitchClamp) * _carryPitchFollow;
            item.GetHoldPose(out _, out Quaternion localRotation);
            rotation = body * Quaternion.Euler(pitch, 0f, 0f) * localRotation;

            Vector3 chest = _hasFinalHead && _chest != null ? transform.TransformPoint(_finalChestLocal)
                : _chest != null ? _chest.position : transform.TransformPoint(0f, 1.1f, 0f);
            // Out along the horizontal heading from where the bent chest really is: a tilted chest forward would swing
            // the item up and down by half a meter.
            Vector3 forward = transform.forward;
            Vector3 scale = item.transform.lossyScale;
            Vector3 half = Vector3.Scale(scale, (_boundsMax - _boundsMin) * 0.5f);
            Vector3 center = chest + Vector3.up * _carryHeightFromChest
                           + forward * (_carryMinChestForward + HalfAlong(rotation, half, forward));
            position = center - rotation * Vector3.Scale(scale, (_boundsMin + _boundsMax) * 0.5f);
        }

        /// <summary>
        /// Closest point on the item's colliders to <paramref name="point"/>, with the item at the given (new) pose.
        /// Analytic on box/sphere/capsule (held items' colliders may be disabled, so no physics queries); other shapes
        /// fall back to their bounds box. A point inside a box is pushed out through the nearest face.
        /// </summary>
        private Vector3 SnapToItem(HeldItemBase item, Vector3 position, Quaternion rotation, Vector3 point, Vector3 exit)
        {
            if (_itemColliders == null || _itemColliders.Length == 0) return point;
            Matrix4x4 itemNow = Matrix4x4.TRS(position, rotation, item.transform.lossyScale);
            Vector3 best = point;
            float bestSqr = float.MaxValue;
            for (int i = 0; i < _itemColliders.Length; i++)
            {
                Matrix4x4 toWorld = itemNow * _colliderInItem[i];
                Matrix4x4 toLocal = toWorld.inverse;
                Vector3 local = toLocal.MultiplyPoint3x4(point);
                Vector3 exitLocal = toLocal.MultiplyVector(exit).normalized;
                if (!TryClosestOnShape(_itemColliders[i], local, exitLocal, out Vector3 onLocal)) continue;
                Vector3 onWorld = toWorld.MultiplyPoint3x4(onLocal);
                float sqr = (onWorld - point).sqrMagnitude;
                if (sqr < bestSqr) { bestSqr = sqr; best = onWorld; }
            }
            return best;
        }

        private static bool TryClosestOnShape(Collider collider, Vector3 p, Vector3 exit, out Vector3 closest)
        {
            closest = ClosestOnShape(collider, p, exit, out bool supported);
            return supported;
        }

        private static Vector3 ClosestOnShape(Collider collider, Vector3 p, Vector3 exit, out bool supported)
        {
            supported = true;
            switch (collider)
            {
                case SphereCollider sphere:
                {
                    Vector3 d = p - sphere.center;
                    return sphere.center + (d.sqrMagnitude > 1e-8f ? d.normalized : Vector3.up) * sphere.radius;
                }
                case CapsuleCollider capsule:
                {
                    Vector3 axis = capsule.direction == 0 ? Vector3.right : capsule.direction == 1 ? Vector3.up : Vector3.forward;
                    float halfLine = Mathf.Max(0f, capsule.height * 0.5f - capsule.radius);
                    Vector3 onLine = capsule.center + axis * Mathf.Clamp(Vector3.Dot(p - capsule.center, axis), -halfLine, halfLine);
                    Vector3 d = p - onLine;
                    Vector3 n = d.sqrMagnitude > 1e-8f ? d.normalized : Vector3.Cross(axis, Vector3.forward).normalized;
                    return onLine + n * capsule.radius;
                }
                case BoxCollider box:
                    return ClosestOnBox(box.center, box.size * 0.5f, p, exit);
                case MeshCollider mesh when mesh.sharedMesh != null:
                    return ClosestOnBox(mesh.sharedMesh.bounds.center, mesh.sharedMesh.bounds.extents, p, exit);
                default:
                    supported = false; // a mesh collider without a mesh, a wheel or terrain collider
                    return p;
            }
        }

        private static Vector3 ClosestOnBox(Vector3 center, Vector3 half, Vector3 p, Vector3 exit)
        {
            Vector3 d = p - center;
            Vector3 c = new(Mathf.Clamp(d.x, -half.x, half.x), Mathf.Clamp(d.y, -half.y, half.y), Mathf.Clamp(d.z, -half.z, half.z));
            if (c != d) return center + c;
            // Inside: out along the exit direction to the first face.
            float t = float.MaxValue;
            for (int axis = 0; axis < 3; axis++)
            {
                if (Mathf.Abs(exit[axis]) < 1e-5f) continue;
                float face = exit[axis] > 0f ? half[axis] : -half[axis];
                t = Mathf.Min(t, (face - d[axis]) / exit[axis]);
            }
            return t < float.MaxValue ? center + d + exit * t : center + d;
        }

        /// <summary>Half size of a box (rotation, scaled half extents) along a world direction.</summary>
        private static float HalfAlong(Quaternion rotation, Vector3 half, Vector3 direction)
        {
            Vector3 d = Quaternion.Inverse(rotation) * direction;
            return Mathf.Abs(d.x * half.x) + Mathf.Abs(d.y * half.y) + Mathf.Abs(d.z * half.z);
        }

        /// <summary>Item-local box around the item's meshes (unscaled axes), cached per item.</summary>
        private void ResolveBounds(HeldItemBase item)
        {
            if (item == _boundsItem) return;
            _boundsItem = item;
            Transform root = item.transform;
            // Solid colliders and their pose in the item's space (scale included), for palm contact.
            var colliders = new System.Collections.Generic.List<Collider>();
            foreach (Collider c in item.GetComponentsInChildren<Collider>(true))
                if (!c.isTrigger) colliders.Add(c);
            _itemColliders = colliders.ToArray();
            _colliderInItem = new Matrix4x4[_itemColliders.Length];
            for (int i = 0; i < _itemColliders.Length; i++)
                _colliderInItem[i] = root.worldToLocalMatrix * _itemColliders[i].transform.localToWorldMatrix;
            bool any = false;
            Vector3 min = Vector3.zero, max = Vector3.zero;
            foreach (Renderer r in item.GetComponentsInChildren<Renderer>(true))
            {
                if (r is not MeshRenderer && r is not SkinnedMeshRenderer) continue;
                Bounds b = r.localBounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    Vector3 p = root.InverseTransformPoint(r.transform.TransformPoint(corner));
                    if (!any) { min = max = p; any = true; }
                    else { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
                }
            }
            if (!any) Debug.LogError($"[PlayerBodyAnimator] Big item {item.name} has no mesh renderers; hands go to its pivot.", item);
            _boundsMin = min;
            _boundsMax = max;
        }

        /// <summary>
        /// A free hand keeps the clip's pose despite the look-at bend: here the bones are still the animated pose without
        /// look-at, so pinning hand and elbow to it stops the bent chest from swinging the arms through the body.
        /// </summary>
        private void PinFreeHand(AvatarIKGoal goal, AvatarIKHint hint, HumanBodyBones handBone, HumanBodyBones elbowBone)
        {
            _animator.SetIKRotationWeight(goal, 0f);
            Transform hand = _animator.GetBoneTransform(handBone);
            Transform elbow = _animator.GetBoneTransform(elbowBone);
            if (_freeHandPin <= 0f || hand == null || elbow == null)
            {
                _animator.SetIKPositionWeight(goal, 0f);
                _animator.SetIKHintPositionWeight(hint, 0f);
                return;
            }
            _animator.SetIKPositionWeight(goal, _freeHandPin);
            _animator.SetIKPosition(goal, hand.position);
            _animator.SetIKHintPositionWeight(hint, _freeHandPin);
            _animator.SetIKHintPosition(hint, elbow.position);
        }

        private void ApplyRightHand(bool climbing)
        {
            if (ApplyCarry(climbing)) return;
            HeldItemBase item = _sync.ResolveHandItem();
            bool wantHand = item != null
                         && item.CurrentSlot.Value == HeldSlot.InHand
                         && !climbing
                         && !_state.Has(PlayerAnimNetState.StateFlags.Carrying);

            _handWeight = Mathf.MoveTowards(_handWeight, wantHand ? 1f : 0f, _handBlendPerStep);
            _handIkActive = false;
            if (_handWeight <= 0f || item == null)
            {
                PinFreeHand(AvatarIKGoal.RightHand, AvatarIKHint.RightElbow, HumanBodyBones.RightHand, HumanBodyBones.RightLowerArm);
                ApplyActionLeftHand(_hadActionLeft);
                return;
            }

            ResolveGrip(item);
            GripInItem(item, out Vector3 gripOffset, out Quaternion gripInItem);
            ComputeHoldPose(item, out Vector3 gripPoint, out Quaternion gripFrame, out Quaternion handFrame, out Vector3 elbowHint,
                out Vector3 itemGripPoint, out Quaternion itemGripFrame);

            // The wrist goes where the palm ends up on the grip; the hand bone itself is turned after the update.
            Quaternion handRotation = handFrame * Quaternion.Inverse(_handFrameInBone);
            Vector3 wrist = gripPoint - handRotation * _palmFromWrist;
            Vector3 shoulder = ShoulderPosition();
            Vector3 fromShoulder = wrist - shoulder;
            wrist = shoulder + Vector3.ClampMagnitude(fromShoulder, _rightArmLength * _maxReach);

            _handGoal = gripPoint;
            _handRotationGoal = handRotation;
            _remoteItemRotation = itemGripFrame * Quaternion.Inverse(gripInItem);
            _remoteItemPosition = itemGripPoint - _remoteItemRotation * gripOffset;
            _handIkActive = true;

            _animator.SetIKPositionWeight(AvatarIKGoal.RightHand, _handWeight * _handPositionWeight);
            _animator.SetIKRotationWeight(AvatarIKGoal.RightHand, 0f);
            _animator.SetIKPosition(AvatarIKGoal.RightHand, wrist);
            _animator.SetIKHintPositionWeight(AvatarIKHint.RightElbow, _handWeight);
            _animator.SetIKHintPosition(AvatarIKHint.RightElbow, elbowHint);
            ApplyActionLeftHand(_hadActionLeft);
        }

        /// <summary>Right shoulder after the last update (look-at bend applied); the pre-look-at bone until the first tick.</summary>
        private Vector3 ShoulderPosition() =>
            _hasFinalHead ? transform.TransformPoint(_finalShoulderLocal) : _rightShoulder.position;

        /// <summary>The item's grip point and frame in its own axes (rotation only: item roots may be scaled).</summary>
        private void GripInItem(HeldItemBase item, out Vector3 offset, out Quaternion rotation)
        {
            Transform root = item.transform;
            Quaternion toItem = Quaternion.Inverse(root.rotation);
            if (_gripIsExplicit)
            {
                offset = toItem * (_gripTransform.position - root.position);
                rotation = toItem * _gripTransform.rotation;
            }
            else
            {
                offset = toItem * (root.TransformPoint(_defaultGripOffset) - root.position);
                rotation = Quaternion.identity;
            }
        }

        /// <summary>
        /// Grip point and frames for the held item from the body: off the shoulder, following the gaze (damped, clamped),
        /// or at the lips for an IRemoteMouthHold item, blended by its own timeline.
        /// </summary>
        private void ComputeHoldPose(HeldItemBase item, out Vector3 gripPoint, out Quaternion gripFrame,
            out Quaternion handFrame, out Vector3 elbowHint, out Vector3 itemGripPoint, out Quaternion itemGripFrame)
        {
            Quaternion body = transform.rotation;
            float pitch = Mathf.Clamp(_state.Pitch, -_holdPitchClamp, _holdPitchClamp) * _holdPitchFollow;
            Quaternion armAim = body * Quaternion.Euler(pitch, 0f, 0f);
            // The item points exactly where the player looks (a flashlight lights it, as the unobserved viewmodel pose
            // does); only the arm placement is damped and clamped, the wrist bends for the rest.
            Quaternion aim = body * Quaternion.Euler(Mathf.Clamp(_state.Pitch, -89f, 89f), 0f, 0f);
            // From where the shoulder really is after the look-at bend.
            Vector3 shoulder = ShoulderPosition();
            gripPoint = shoulder + armAim * _holdFromShoulder;
            if (_hasFinalHead && _chest != null)
            {
                // Keep the grip in front of the bent chest: push it out along the chest's forward, never along the aim.
                Quaternion chestBend = _finalChestInBody * Quaternion.Inverse(Quaternion.Inverse(body) * _chest.rotation);
                Vector3 chestForward = body * chestBend * Vector3.forward;
                Vector3 chest = transform.TransformPoint(_finalChestLocal);
                float ahead = Vector3.Dot(gripPoint - chest, chestForward);
                if (ahead < _holdMinChestForward) gripPoint += chestForward * (_holdMinChestForward - ahead);
            }
            gripFrame = aim;
            handFrame = aim * Quaternion.LookRotation(_holdKnuckles, _holdPalm);
            elbowHint = transform.TransformPoint(_elbowHintLocal);
            itemGripPoint = gripPoint;
            // The item's in-hand rotation (ModifyHoldPose, CameraRoot space in first person) turns it in the hand here too.
            item.GetHoldPose(out _, out Quaternion holdLocal);
            itemGripFrame = gripFrame * holdLocal;
            ApplyHeldAction(item, shoulder, ref gripPoint, ref gripFrame, ref handFrame, ref elbowHint, ref itemGripPoint, ref itemGripFrame);
        }

        /// <summary>
        /// Hand frame in the hand bone's axes from the bind pose: knuckles = wrist to the middle finger's first joint,
        /// palm normal from the knuckle line. Rig-independent, so the wrist turns the same on any humanoid.
        /// </summary>
        private void InitHandFrame()
        {
            _leftHand = _animator.GetBoneTransform(HumanBodyBones.LeftHand);
            BuildHandFrame(_rightHand, false, out _handFrameInBone, out _palmFromWrist);
            if (_leftHand != null) BuildHandFrame(_leftHand, true, out _leftHandFrameInBone, out _leftPalmFromWrist);
        }

        /// <summary>Hand frame (knuckles, palm normal) and the palm point, in the hand bone's axes, from the bind pose.</summary>
        private void BuildHandFrame(Transform hand, bool left, out Quaternion frameInBone, out Vector3 palmFromWrist)
        {
            Transform middle = _animator.GetBoneTransform(left ? HumanBodyBones.LeftMiddleProximal : HumanBodyBones.RightMiddleProximal);
            Transform index = _animator.GetBoneTransform(left ? HumanBodyBones.LeftIndexProximal : HumanBodyBones.RightIndexProximal);
            Transform little = _animator.GetBoneTransform(left ? HumanBodyBones.LeftLittleProximal : HumanBodyBones.RightLittleProximal);
            if (little == null) little = _animator.GetBoneTransform(left ? HumanBodyBones.LeftRingProximal : HumanBodyBones.RightRingProximal);
            Vector3 knuckles, palm;
            if (middle != null && index != null && little != null)
            {
                knuckles = middle.position - hand.position;
                palm = Vector3.Cross(knuckles, index.position - little.position).normalized;
                if (left) palm = -palm; // mirrored finger order flips the cross product
            }
            else
            {
                Debug.LogWarning($"[{nameof(PlayerBodyAnimator)}] {name}: no {(left ? "left" : "right")} finger bones, the wrist uses the forearm axis.", this);
                Transform elbow = _animator.GetBoneTransform(left ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm);
                knuckles = (hand.position - elbow.position).normalized * 0.08f;
                palm = -hand.up;
            }
            if (_flipPalm) palm = -palm;
            Quaternion toBone = Quaternion.Inverse(hand.rotation);
            frameInBone = toBone * Quaternion.LookRotation(knuckles, palm);
            palmFromWrist = toBone * (knuckles * _palmAlongFingers + palm * _palmOut);
        }

        private void ResolveGrip(HeldItemBase item)
        {
            if (item == _gripItem) return;

            _gripItem = item;
            Transform explicitGrip = FindDeepChild(item.transform, _gripChildName);
            _gripIsExplicit = explicitGrip != null;
            _gripTransform = _gripIsExplicit ? explicitGrip : item.transform;
        }

        private static Transform FindDeepChild(Transform parent, string childName)
        {
            foreach (Transform child in parent)
            {
                if (child.name == childName) return child;
                Transform found = FindDeepChild(child, childName);
                if (found != null) return found;
            }
            return null;
        }

        // The network interpolator writes the owner's viewmodel pose every frame; between ticks the last tick's body-built
        // pose is held in player-root space, so it keeps up on a moving train.

        /// <summary>
        /// Body not animated (off screen): the same hold as on screen from the last animated shoulder and the live pitch,
        /// instead of the owner's viewmodel pose, so the item (a flashlight's beam) does not jump when the body comes into view.
        /// </summary>
        private void PlaceItemOffscreen(HeldItemBase item)
        {
            PlayerAnimNetState state = _sync.State;
            if (state.Has(PlayerAnimNetState.StateFlags.Climbing)) return;
            if (state.Has(PlayerAnimNetState.StateFlags.Carrying))
            {
                if (_head == null) return;
                ComputeCarryPose(item, state.Pitch, out Vector3 carryPosition, out Quaternion carryRotation);
                item.transform.SetPositionAndRotation(carryPosition, carryRotation);
                return;
            }
            ResolveGrip(item);
            GripInItem(item, out Vector3 gripOffset, out Quaternion gripInItem);
            Quaternion body = transform.rotation;
            float armPitch = Mathf.Clamp(state.Pitch, -_holdPitchClamp, _holdPitchClamp) * _holdPitchFollow;
            Vector3 grip = transform.TransformPoint(_finalShoulderLocal) + body * Quaternion.Euler(armPitch, 0f, 0f) * _holdFromShoulder;
            Quaternion rotation = body * Quaternion.Euler(Mathf.Clamp(state.Pitch, -89f, 89f), 0f, 0f) * Quaternion.Inverse(gripInItem);
            item.transform.SetPositionAndRotation(grip - rotation * gripOffset, rotation);
        }

        private void HoldRemoteItem(bool ticked)
        {
            HeldItemBase item = _sync.ResolveHandItem();
            if (item != _holdItem)
            {
                _holdItem = item;
                _itemHold.Reset();
            }

            if (item == null || item.CurrentSlot.Value != HeldSlot.InHand) return;

            // The body-built pose, shifted by exactly how far the palm fell short of the grip target.
            if (ticked && _animatedThisFrame && _handIkActive)
            {
                Vector3 palm = _rightHand.position + _rightHand.rotation * _palmFromWrist;
                item.transform.SetPositionAndRotation(_remoteItemPosition + (palm - _handGoal), _remoteItemRotation);
            }
            else if (ticked && _animatedThisFrame && _carryIkActive)
                item.transform.SetPositionAndRotation(_remoteItemPosition, _remoteItemRotation);
            else if (ticked && !_animatedThisFrame && _hasFinalHead && !_frozenState.IsFrozen)
                PlaceItemOffscreen(item);

            _itemHold.Apply(item.transform, _sync.transform, ticked);
        }

        /// <summary>The owner's local first-person clone (null for observers, before ownership or when switched off).</summary>
        public FirstPersonBody FirstPerson { get; private set; }

        public float MaxLocoSpeedMultiplier => _maxLocoSpeedMultiplier;
        public float LocoCadence => _locoCadence;
        public float RunCadence => _runCadence;
        public float ClimbClipMetersPerSecond => _climbClipMetersPerSecond;

        /// <summary>Creates or destroys the owner's first-person clone (owner only; cheat fpbody.on/off). True when it exists after the call.</summary>
        public bool SetFirstPersonBody(bool on)
        {
            if (!on)
            {
                if (FirstPerson != null) Destroy(FirstPerson.gameObject);
                FirstPerson = null;
                return false;
            }
            if (FirstPerson != null) return true;
            if (!_sync.IsLocalOwner) return false;

            PlayerComponentsContainer player = GetComponentInParent<PlayerComponentsContainer>();
            Transform cameraRoot = player != null && player.CameraController != null ? player.CameraController.CameraRoot : null;
            if (cameraRoot == null)
            {
                Debug.LogError("[FirstPersonBody] No camera root on the owner: the first-person body is skipped.", this);
                return false;
            }
            FirstPerson = FirstPersonBody.Create(this, _sync, player.transform, cameraRoot, FirstPersonBodySettings.Instance);
            return FirstPerson != null;
        }

        private bool _ownBodyDrawn;

        /// <summary>
        /// Dev views only (cheat fpbody.third): draws the owner's own networked body in the Game view, or back to its
        /// first-person rule (shadow only). No effect on remote bodies.
        /// </summary>
        public void SetOwnBodyDrawn(bool drawn)
        {
            if (!_sync.IsLocalOwner) return;
            _ownBodyDrawn = drawn;
            ShadowCastingMode mode = drawn ? ShadowCastingMode.On : ShadowCastingMode.ShadowsOnly;
            foreach (Renderer r in _renderers)
                if (r != null) r.shadowCastingMode = mode;
        }

        private void ApplyOwnership()
        {
            _ownershipApplied = true;
            if (!_sync.IsLocalOwner) return;

            // Own body isn't drawn in first person (head in camera, arms vs viewmodel), but its shadow stays. The own hat
            // follows the same rule via Hat.ApplyLocalWearerVisibility since it isn't a model child and can be worn anytime.
            foreach (Renderer r in _renderers)
                r.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            OwnerBodyShadow.Tag(_renderers); // its shadow must not fall on the first-person clone

            if (FirstPersonBodySettings.Instance.Enabled) SetFirstPersonBody(true);

#if UNITY_EDITOR
            // Dev (ShowOwnBodyInSceneView): set shadow mode per camera; URP calls beginCameraRendering before culling,
            // so the Scene view sees the body and the Game view doesn't.
            if (DevLaunchSettingsSO.ShowOwnBodyInSceneViewActive)
            {
                RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
                _sceneViewHook = true;
            }
#endif
        }

#if UNITY_EDITOR
        private bool _sceneViewHook;

        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera cam)
        {
            ShadowCastingMode mode = cam.cameraType == CameraType.SceneView || _ownBodyDrawn
                ? ShadowCastingMode.On
                : ShadowCastingMode.ShadowsOnly;
            foreach (Renderer r in _renderers)
                if (r != null) r.shadowCastingMode = mode;
        }

        private void OnDestroy()
        {
            if (_sceneViewHook) RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
        }
#endif

        // Hat anchor: identical on all clients, no owner branch; it follows the retro-stepped head pose.
        // Not parented to the bone: Forgotten's Armature is imported at ×100 scale (Blender centimeters), which would
        // give the child localScale 0.01 and bone-unit positions. Instead the anchor is a child of Body (scale 1)
        // copying head position and rotation but not scale, so it and Hat._wearLocal* stay in real meters.

        /// <summary>
        /// Called in Awake, not on spawn: the animator hasn't stepped yet so the bone is guaranteed to be in bind pose,
        /// and the anchor is in place before any hat attaches.
        /// </summary>
        private void InitHatAnchor()
        {
            if (_hatAnchor == null || _head == null) return;

            _headToBodyAxes = Quaternion.Inverse(_head.rotation) * transform.rotation;
            _hatAnchor.SetParent(transform, worldPositionStays: false);
            _hatAnchor.localScale = Vector3.one;
            FollowHeadWithHatAnchor();
        }

        private void FollowHeadWithHatAnchor()
        {
            if (_hatAnchor == null || _head == null) return;

            Quaternion anchorRotation = _head.rotation * _headToBodyAxes;
            _hatAnchor.SetPositionAndRotation(_head.position + anchorRotation * _hatAnchorOffsetFromHead, anchorRotation);
        }

        /// <summary>Awake, bind pose: records each anchor's authored pose in its bone's frame, then moves it under Body (scale 1, see hat note).</summary>
        private void InitBoneAnchors()
        {
            for (int i = 0; i < _boneAnchors.Length; i++)
            {
                ref BoneAnchor entry = ref _boneAnchors[i];
                if (entry.Anchor == null)
                {
                    Debug.LogError($"[PlayerBodyAnimator] Bone anchor #{i} has no transform.", this);
                    continue;
                }

                entry.BoneTransform = _animator.GetBoneTransform(entry.Bone);
                if (entry.BoneTransform == null)
                {
                    Debug.LogError($"[PlayerBodyAnimator] Bone {entry.Bone} missing for anchor '{entry.Anchor.name}'.", this);
                    continue;
                }

                entry.BoneToBodyAxes = Quaternion.Inverse(entry.BoneTransform.rotation) * transform.rotation;
                Quaternion frame = entry.BoneTransform.rotation * entry.BoneToBodyAxes;
                entry.OffsetInBodyAxes = Quaternion.Inverse(frame) * (entry.Anchor.position - entry.BoneTransform.position);
                entry.RotationInBodyAxes = Quaternion.Inverse(frame) * entry.Anchor.rotation;

                entry.Anchor.SetParent(transform, worldPositionStays: true);
                entry.Anchor.localScale = Vector3.one;
            }
        }

        /// <summary>
        /// Tick: records the new bone-driven pose (Body-local; anchors are Body children). Observers snap to it (retro);
        /// the owner glides from the previous tick pose over one step so its own pocket items move smoothly.
        /// </summary>
        private void FollowBonesWithAnchors(bool smooth)
        {
            _anchorTickTime = Time.time;
            // StepDeltaTime is 0 on every frame between ticks, so the blend must keep its own copy.
            _anchorStepDuration = RetroAnimationClock.StepDeltaTime;
            Quaternion toLocal = Quaternion.Inverse(transform.rotation);
            for (int i = 0; i < _boneAnchors.Length; i++)
            {
                ref BoneAnchor entry = ref _boneAnchors[i];
                if (entry.BoneTransform == null) continue;
                Quaternion frame = entry.BoneTransform.rotation * entry.BoneToBodyAxes;
                Vector3 worldPos = entry.BoneTransform.position + frame * entry.OffsetInBodyAxes;
                entry.PrevLocalPos = entry.HasTarget ? entry.Anchor.localPosition : transform.InverseTransformPoint(worldPos);
                entry.PrevLocalRot = entry.HasTarget ? entry.Anchor.localRotation : toLocal * frame * entry.RotationInBodyAxes;
                entry.NextLocalPos = transform.InverseTransformPoint(worldPos);
                entry.NextLocalRot = toLocal * frame * entry.RotationInBodyAxes;
                entry.HasTarget = true;
                if (!smooth) entry.Anchor.SetLocalPositionAndRotation(entry.NextLocalPos, entry.NextLocalRot);
            }
        }

        /// <summary>Owner only, every frame: blends anchors from the previous tick pose to the latest one.</summary>
        private void BlendAnchorsSmooth()
        {
            float step = _anchorStepDuration;
            float t = step > 0f ? Mathf.Clamp01((Time.time - _anchorTickTime) / step) : 1f;
            foreach (BoneAnchor entry in _boneAnchors)
            {
                if (!entry.HasTarget) continue;
                entry.Anchor.SetLocalPositionAndRotation(
                    Vector3.Lerp(entry.PrevLocalPos, entry.NextLocalPos, t),
                    Quaternion.Slerp(entry.PrevLocalRot, entry.NextLocalRot, t));
            }
        }

        private float _anchorTickTime;
        private float _anchorStepDuration;

        private bool IsAnyRendererVisible()
        {
            foreach (Renderer r in _renderers)
                if (r.enabled && r.isVisible) return true;
            return false;
        }
    }
}
