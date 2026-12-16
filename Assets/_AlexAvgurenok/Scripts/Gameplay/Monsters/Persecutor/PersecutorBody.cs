using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The persecutor's body: procedural stop-motion animation on the Triangel skeleton. No clips: the pose is
    /// built in code from PersecutorMonster state (offset, height, speed, state, time in state) on each machine,
    /// so nothing goes over the network.
    ///
    /// Stop-motion: the pose and even the root update only _framesPerSecond times a second and hold between
    /// frames, Harryhausen-style. The root snaps too, otherwise a planted foot would slide with the body and pop back.
    ///
    /// Gait: spikes are planted in the world and stay put while in support (no sliding); the swing follows an arc.
    /// The pelvis dips on each spike impact and the arms barely swing, for weight. The pyramid (Void) stays level
    /// and faces the train like a celestial body.
    ///
    /// Rig limits (Triangel_RIG_README): head sideways &lt;= 4 deg, clavicle up &lt;= 6 deg, arm out &lt;= 50 deg, never
    /// inward (claw hits leg), spikes spread &gt;= 1.3 m, Void up &lt;= 1.4 m, Void pitch &lt;= 15 deg / roll &lt;= 10 deg.
    /// All "divine" motion goes through Void and the torso, not the neck.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(PersecutorMonster))]
    [DefaultExecutionOrder(100)] // after PersecutorMonster, so the pose uses fresh state
    public class PersecutorBody : MonoBehaviour
    {
        private const float Left = -1f;
        private const float Right = 1f;

        [Header("Stop-motion")]
        [Tooltip("Animation frames per second. The player uses 12; the colossus fewer, noticeably puppet-like.")]
        [SerializeField, Range(2f, 24f)] private float _framesPerSecond = 6f;
        [Tooltip("How fast the pose catches up to its target (1/s). Lower = heavier and more sluggish.")]
        [SerializeField, Min(0.5f)] private float _poseResponse = 3.5f;

        [Header("Gait")]
        [Tooltip("|X| of spike tips from the walk axis, m. Rig: no narrower than 0.65 (spikes scrape).")]
        [SerializeField, Min(0.65f)] private float _footSpread = 1.4f;
        [Tooltip("Step length = base + factor x speed, capped at max (legs are 13 m).")]
        [SerializeField] private float _stepBase = 2.5f;
        [SerializeField] private float _stepPerSpeed = 0.9f;
        [SerializeField] private float _stepMax = 12f;
        [Tooltip("Fraction of the cycle one leg is airborne. Under half = long double support, heavy.")]
        [SerializeField, Range(0.2f, 0.55f)] private float _swingFraction = 0.42f;
        [SerializeField] private float _liftBase = 0.6f;
        [SerializeField] private float _liftPerStep = 0.15f;
        [Tooltip("How far the pelvis drops below rest while walking: base + factor x speed, m.")]
        [SerializeField] private float _crouchBase = 0.45f;
        [SerializeField] private float _crouchPerSpeed = 0.1f;
        [Tooltip("Pelvis bob per step, m.")]
        [SerializeField] private float _bob = 0.7f;
        [Tooltip("Extra pelvis dip on the spike impact frame, m.")]
        [SerializeField] private float _impactDip = 0.45f;
        [SerializeField] private float _sway = 0.4f;
        [SerializeField] private float _pelvisYaw = 5f;
        [SerializeField] private float _pelvisRoll = 2.5f;
        [Tooltip("Forward torso lean: base + factor x speed, degrees.")]
        [SerializeField] private float _leanBase = 4f;
        [SerializeField] private float _leanPerSpeed = 1.2f;

        [Header("Arms")]
        [SerializeField] private float _armHangPitch = 5f;
        [Tooltip("Arm abduction outward, degrees. Below ~8 the claws hit the spikes during swing.")]
        [SerializeField, Range(6f, 50f)] private float _armAbduct = 9f;
        [Tooltip("Arm swing per step, degrees. The colossus barely swings.")]
        [SerializeField] private float _armSwing = 3f;
        [SerializeField] private float _elbowBend = 8f;
        [Tooltip("How far the arms trail back per m/s.")]
        [SerializeField] private float _armTrailPerSpeed = 1.2f;
        [Tooltip("Claws stay at least this high above support, m: when crouching the elbow bends automatically.")]
        [SerializeField, Min(0f)] private float _clawClearance = 1.2f;

        [Header("Pyramid (Void)")]
        [SerializeField, Range(0f, 1.4f)] private float _hover = 0.8f;
        [SerializeField, Min(1f)] private float _hoverPeriod = 11f;
        [Tooltip("How far the head (pyramid) turns toward the train, degrees.")]
        [SerializeField, Range(0f, 60f)] private float _lookYawMax = 45f;
        [SerializeField, Min(10f)] private float _lookRange = 700f;
        [Tooltip("1 = the head doesn't nod with the torso at all.")]
        [SerializeField, Range(0f, 1f)] private float _headKeepLevel = 0.75f;

        [Header("Crosses")]
        [SerializeField] private float _shudderDeg = 5f;
        [SerializeField] private float _shudderHz = 1.6f;
        [SerializeField] private float _shudderDamping = 1.8f;

        [Header("Train Grip")]
        [Tooltip("Where the claws grip the locomotive, in its root space: half-width, height, Z (negative = toward the tail).")]
        [SerializeField] private float _trainGripHalfWidth = 2.7f;
        [SerializeField] private float _trainGripHeight = 3.4f;
        [SerializeField] private float _trainGripZ = -4.5f;

        [Header("Climb")]
        [Tooltip("Meters climbed per arm cycle.")]
        [SerializeField, Min(2f)] private float _climbStroke = 8f;
        [Tooltip("Grab height above the root, m (shoulder is 18).")]
        [SerializeField] private float _climbReach = 26f;
        [SerializeField] private float _climbFootHeight = 6.5f;

        /// <summary>A spike (or impact) touched support: world point and strength (1 = normal step). Fires on every machine.</summary>
        public event Action<Vector3, float> Footfall;

        private struct Limb
        {
            public Transform A, B, C, Tip;
            public float LenA, LenB, LenC;
            public bool IsValid => A != null && B != null && C != null && Tip != null;
        }

        private struct Foot
        {
            public Vector3 Plant;
            public Vector3 From;
            public bool Swinging;
            public bool Valid;
        }

        /// <summary>Pose parameters in character space (+Z forward, degrees and meters).</summary>
        private struct PoseParams
        {
            public Vector3 Hips;      // pelvis offset, m
            public Vector3 HipsRot;   // x pitch, y yaw, z roll
            public Vector3 Spine;     // spread across the whole spine
            public Vector3 Neck;      // x nod, y turn
            public float ShoulderL, ShoulderR;
            public Vector2 ArmL, ArmR; // x forward, y outward
            public float ElbowL, ElbowR;
            public float WristL, WristR;
            public float Look;        // 0..1, how much it looks at the train
            public Vector3 VoidTilt;  // x pitch, z roll
            public float VoidSpin;    // pyramid yaw around vertical
            public float Hover;       // m

            public static PoseParams Lerp(in PoseParams a, in PoseParams b, float t) => new()
            {
                Hips = Vector3.Lerp(a.Hips, b.Hips, t),
                HipsRot = Vector3.Lerp(a.HipsRot, b.HipsRot, t),
                Spine = Vector3.Lerp(a.Spine, b.Spine, t),
                Neck = Vector3.Lerp(a.Neck, b.Neck, t),
                ShoulderL = Mathf.Lerp(a.ShoulderL, b.ShoulderL, t),
                ShoulderR = Mathf.Lerp(a.ShoulderR, b.ShoulderR, t),
                ArmL = Vector2.Lerp(a.ArmL, b.ArmL, t),
                ArmR = Vector2.Lerp(a.ArmR, b.ArmR, t),
                ElbowL = Mathf.Lerp(a.ElbowL, b.ElbowL, t),
                ElbowR = Mathf.Lerp(a.ElbowR, b.ElbowR, t),
                WristL = Mathf.Lerp(a.WristL, b.WristL, t),
                WristR = Mathf.Lerp(a.WristR, b.WristR, t),
                Look = Mathf.Lerp(a.Look, b.Look, t),
                VoidTilt = Vector3.Lerp(a.VoidTilt, b.VoidTilt, t),
                VoidSpin = Mathf.Lerp(a.VoidSpin, b.VoidSpin, t),
                Hover = Mathf.Lerp(a.Hover, b.Hover, t),
            };
        }

        /// <summary>Instant additives over the smoothed pose: step, impact, tremble.</summary>
        private struct Additive
        {
            public Vector3 Hips, HipsRot, Spine;
            public float ArmPitchL, ArmPitchR, Elbow;
        }

        private PersecutorMonster _monster;
        private Animator _animator;
        private bool _rigReady;

        private Transform _hips, _spine, _chest, _upperChest, _neck, _head, _void;
        private Transform _shoulderL, _shoulderR;
        private Limb _legL, _legR, _armL, _armR;
        private Transform[] _crosses = Array.Empty<Transform>();
        private Quaternion[] _crossRest = Array.Empty<Quaternion>();

        private Transform[] _bones = Array.Empty<Transform>();
        private Vector3[] _restPos = Array.Empty<Vector3>();
        private Quaternion[] _restRot = Array.Empty<Quaternion>();

        private Vector3 _restHipsLocal;
        private Quaternion _restHeadChar;
        private Quaternion _restVoidChar;
        private Vector3 _restVoidLocalPos;
        private Quaternion _restVoidLocalRot;

        // Animation state (local to each machine).
        private float _clock;
        private float _time;
        private bool _posedOnce;
        private PersecutorState _lastState;
        private float _lastOffset;
        private float _phase;
        private Foot _footL, _footR;
        private PoseParams _pose;
        private float _crossKick;
        private int _tick;

        private void Awake()
        {
            _monster = GetComponent<PersecutorMonster>();
            _animator = GetComponentInChildren<Animator>();
            _rigReady = BuildRig();
            if (!_rigReady)
                Debug.LogError($"[{nameof(PersecutorBody)}] '{name}': Humanoid rig not found; the body will stay in bind pose.", this);
        }

        private bool BuildRig()
        {
            if (_animator == null || _animator.avatar == null || !_animator.avatar.isHuman) return false;

            // Only this script writes the pose; the controller-less animator is disabled so it doesn't interfere.
            _animator.enabled = false;

            _hips = _animator.GetBoneTransform(HumanBodyBones.Hips);
            _spine = _animator.GetBoneTransform(HumanBodyBones.Spine);
            _chest = _animator.GetBoneTransform(HumanBodyBones.Chest);
            _upperChest = _animator.GetBoneTransform(HumanBodyBones.UpperChest);
            _neck = _animator.GetBoneTransform(HumanBodyBones.Neck);
            _head = _animator.GetBoneTransform(HumanBodyBones.Head);
            _shoulderL = _animator.GetBoneTransform(HumanBodyBones.LeftShoulder);
            _shoulderR = _animator.GetBoneTransform(HumanBodyBones.RightShoulder);
            _void = FindDeep(_head, "Void");

            _legL = MakeLimb(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, "LeftSpike");
            _legR = MakeLimb(HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, "RightSpike");
            _armL = MakeLimb(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, "LeftClaw");
            _armR = MakeLimb(HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, "RightClaw");

            if (_hips == null || _spine == null || _neck == null || _head == null || _void == null ||
                !_legL.IsValid || !_legR.IsValid || !_armL.IsValid || !_armR.IsValid)
                return false;

            var crosses = new System.Collections.Generic.List<Transform>();
            foreach (string side in new[] { "Left", "Right" })
                for (int i = 1; i <= 3; i++)
                {
                    Transform t = FindDeep(_hips, side + "Cross" + i);
                    if (t != null) crosses.Add(t);
                }
            _crosses = crosses.ToArray();
            _crossRest = new Quaternion[_crosses.Length];
            for (int i = 0; i < _crosses.Length; i++) _crossRest[i] = _crosses[i].localRotation;

            _bones = _hips.GetComponentsInChildren<Transform>(true);
            _restPos = new Vector3[_bones.Length];
            _restRot = new Quaternion[_bones.Length];
            for (int i = 0; i < _bones.Length; i++)
            {
                _restPos[i] = _bones[i].localPosition;
                _restRot[i] = _bones[i].localRotation;
            }

            Quaternion inv = Quaternion.Inverse(transform.rotation);
            _restHipsLocal = transform.InverseTransformPoint(_hips.position);
            _restHeadChar = inv * _head.rotation;
            _restVoidChar = inv * _void.rotation;
            _restVoidLocalPos = _void.localPosition;
            _restVoidLocalRot = _void.localRotation;

            _pose = StandPose();
            return true;
        }

        private Limb MakeLimb(HumanBodyBones a, HumanBodyBones b, HumanBodyBones c, string tipName)
        {
            var limb = new Limb
            {
                A = _animator.GetBoneTransform(a),
                B = _animator.GetBoneTransform(b),
                C = _animator.GetBoneTransform(c),
            };
            if (limb.C != null) limb.Tip = FindDeep(limb.C, tipName);
            if (!limb.IsValid) return limb;
            limb.LenA = Vector3.Distance(limb.A.position, limb.B.position);
            limb.LenB = Vector3.Distance(limb.B.position, limb.C.position);
            limb.LenC = Vector3.Distance(limb.C.position, limb.Tip.position);
            return limb;
        }

        private void LateUpdate()
        {
            if (!_rigReady || _monster == null || !_monster.IsSpawned || !_monster.HasPlan || _monster.Path == null) return;

            _clock += Time.deltaTime;
            float interval = 1f / _framesPerSecond;
            if (_posedOnce && _clock < interval) return;

            float dt = _posedOnce ? Mathf.Min(_clock, 0.5f) : interval;
            _clock = _posedOnce ? Mathf.Repeat(_clock - interval, interval) : 0f;
            _time += dt;
            _tick++;
            PoseFrame(dt);
        }

        private void PoseFrame(float dt)
        {
            TrainPath path = _monster.Path;
            PersecutorLegPlan plan = _monster.Plan;
            PersecutorState state = _monster.State;
            float s = _monster.PathOffset;
            float h = _monster.Height;
            float v = _monster.Speed;
            float stateTime = _monster.StateTime;

            // Root: on the path, world up, facing along travel.
            Vector3 rail = path.GetPosition(s);
            Vector3 forward = path.GetRotation(s) * Vector3.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 1e-6f) forward = transform.forward;
            transform.SetPositionAndRotation(rail + Vector3.up * h, Quaternion.LookRotation(forward.normalized, Vector3.up));

            if (!_posedOnce || state != _lastState) EnterState(state, path, plan, s, h);

            ResetRig();

            PoseParams target;
            var add = new Additive();
            bool gait = false;
            bool armIk = false;
            Vector3 handTipL = default, handTipR = default, clawDir = Vector3.down;
            Vector3 clawDirR = Vector3.zero; // zero = same as left
            float armIkWeight = 0f;

            switch (state)
            {
                case PersecutorState.Lurk:
                    target = StandPose();
                    target.Neck.x = -12f; // looks up at the wall
                    target.Look = 0f;
                    break;

                case PersecutorState.Climb:
                    target = ClimbPose(path, plan, h, out handTipL, out handTipR, out clawDir);
                    armIk = true;
                    armIkWeight = 1f;
                    break;

                case PersecutorState.Mantle:
                    target = MantlePose(path, plan, Mathf.Clamp01(stateTime / _monster.MantleSeconds),
                        out handTipL, out handTipR, out clawDir, out armIkWeight);
                    armIk = armIkWeight > 0f;
                    break;

                case PersecutorState.Fall:
                    target = FallPose(stateTime);
                    break;

                case PersecutorState.Land:
                    target = LandPose(stateTime, ref add);
                    break;

                case PersecutorState.Ponder:
                    target = PonderPose(stateTime, _monster.MoodSeed);
                    gait = true;
                    break;

                case PersecutorState.Frustrated:
                    target = FrustratedPose(stateTime, ref add);
                    gait = true;
                    break;

                case PersecutorState.Surge:
                    target = WalkPose(v);
                    target.Spine.x += 7f;
                    target.Neck.x -= 7f;
                    target.ArmL = target.ArmR = new Vector2(-18f, 22f);
                    target.ElbowL = target.ElbowR = 22f;
                    target.WristL = target.WristR = -10f;
                    gait = true;
                    break;

                case PersecutorState.Hug:
                    target = HugPose(v, ref add);
                    armIkWeight = TrainGrip(out handTipL, out handTipR, out clawDir, out clawDirR);
                    armIk = armIkWeight > 0f;
                    gait = true;
                    break;

                case PersecutorState.Devour:
                    target = DevourPose(stateTime, ref add);
                    armIkWeight = TrainGrip(out handTipL, out handTipR, out clawDir, out clawDirR);
                    armIk = armIkWeight > 0f;
                    break;

                case PersecutorState.Devoured:
                    target = DevouredPose(stateTime);
                    break;

                case PersecutorState.Retreat:
                    target = WalkPose(Mathf.Abs(v));
                    target.Spine.x = 2f;
                    gait = true;
                    break;

                case PersecutorState.Sleep:
                    target = SleepPose(stateTime);
                    gait = true;
                    break;

                case PersecutorState.Winded:
                    target = WindedPose(stateTime);
                    gait = true;
                    break;

                default: // RoofWalk, Pursue
                    target = WalkPose(v);
                    target = LoomOver(target, path, s);
                    if (state == PersecutorState.Pursue) target = Tired(target, _monster.Fatigue, stateTime);
                    gait = true;
                    break;
            }

            float blend = 1f - Mathf.Exp(-_poseResponse * dt);
            _pose = PoseParams.Lerp(_pose, target, blend);

            if (gait) TickGait(path, s, h, v, dt, ref add);
            else _lastOffset = s;

            float lookYaw = LookYaw(path, _pose.Look);
            ApplyBody(_pose, add, lookYaw);
            ApplyArms(_pose, add, armIk, armIkWeight, handTipL, handTipR, clawDir,
                clawDirR == Vector3.zero ? clawDir : clawDirR);
            ApplyLegs(state, path, plan, s, h, stateTime);
            ApplyHead(_pose, lookYaw, path);
            ApplyCrosses(dt);

            _lastState = state;
            _posedOnce = true;
        }

        private void EnterState(PersecutorState state, TrainPath path, PersecutorLegPlan plan, float s, float h)
        {
            switch (state)
            {
                case PersecutorState.Lurk:
                    _footL = PlantedAt(GroundPoint(path, s + 0.6f, Left, h));
                    _footR = PlantedAt(GroundPoint(path, s - 0.6f, Right, h));
                    _pose = StandPose();
                    break;

                case PersecutorState.Land:
                    // Both spikes strike at once, slightly staggered.
                    _footL = PlantedAt(GroundPoint(path, s + 1.2f, Left, 0f));
                    _footR = PlantedAt(GroundPoint(path, s - 1.2f, Right, 0f));
                    _phase = 0.25f;
                    RaiseFootfall(transform.position, 3f);
                    break;
            }
            _lastOffset = s;
        }

        private PoseParams StandPose() => new()
        {
            Hips = new Vector3(0f, -0.5f, 0f),
            Spine = new Vector3(3f, 0f, 0f),
            ArmL = new Vector2(_armHangPitch, _armAbduct),
            ArmR = new Vector2(_armHangPitch, _armAbduct),
            ElbowL = _elbowBend,
            ElbowR = _elbowBend,
            Look = 1f,
            Hover = _hover,
        };

        private PoseParams WalkPose(float v)
        {
            PoseParams p = StandPose();
            p.Hips.y = -(_crouchBase + _crouchPerSpeed * v);
            p.Spine.x = _leanBase + _leanPerSpeed * v;
            float pitch = _armHangPitch - _armTrailPerSpeed * v;
            float abduct = _armAbduct + 0.6f * v;
            p.ArmL = p.ArmR = new Vector2(pitch, abduct);
            return p;
        }

        /// <summary>Caught up at the train's tail: looms over it, torso and pyramid lean forward.</summary>
        private PoseParams LoomOver(PoseParams p, TrainPath path, float s)
        {
            TrainAuthority train = _monster.Train;
            if (train == null) return p;
            float distance = train.CurrentPathOffset - s;
            if (distance < 0f) return p; // never ahead of the train; no looming just in case
            float t = 1f - Mathf.InverseLerp(40f, 90f, distance);
            if (t <= 0f) return p;
            p.Spine.x += 16f * t;
            p.Hips.y -= 1.4f * t;
            p.Neck.x -= 10f * t;
            p.VoidTilt.x += 12f * t;
            p.ArmL.x += 18f * t;
            p.ArmR.x += 18f * t;
            p.ElbowL += 20f * t;
            p.ElbowR += 20f * t;
            return p;
        }

        /// <summary>Pondering: settles, torso turns, one arm slowly rises forward, the pyramid tilts.</summary>
        private PoseParams PonderPose(float t, int seed)
        {
            float side = (seed & 1) == 0 ? Left : Right;
            float e = Mathf.SmoothStep(0f, 1f, t / 1.6f);
            PoseParams p = StandPose();
            p.Hips.y = -0.5f - 0.6f * e;
            p.Spine = new Vector3(3f + 5f * e, 9f * side * e, 0f);
            p.Neck.x = -4f * e;
            p.VoidTilt = new Vector3(6f * e, 0f, 9f * side * e);
            p.VoidSpin = 22f * side * e * Mathf.Sin(t * 0.45f);
            p.Hover = _hover + 0.4f * e;

            float reach = Mathf.SmoothStep(0f, 1f, (t - 0.6f) / 2.4f);
            if (side < 0f)
            {
                p.ArmL = new Vector2(Mathf.Lerp(_armHangPitch, 50f, reach), Mathf.Lerp(_armAbduct, 18f, reach));
                p.ElbowL = Mathf.Lerp(_elbowBend, 28f, reach);
                p.WristL = 16f * reach;
            }
            else
            {
                p.ArmR = new Vector2(Mathf.Lerp(_armHangPitch, 50f, reach), Mathf.Lerp(_armAbduct, 18f, reach));
                p.ElbowR = Mathf.Lerp(_elbowBend, 28f, reach);
                p.WristR = 16f * reach;
            }
            return p;
        }

        /// <summary>
        /// Frustration: reaches both arms toward the departing train, holds them (trembling), then slumps,
        /// arms hanging, and slowly rocks until despawn.
        /// </summary>
        private PoseParams FrustratedPose(float t, ref Additive add)
        {
            PoseParams p = StandPose();
            float reach = Mathf.SmoothStep(0f, 1f, t / 2.2f);
            float slump = Mathf.SmoothStep(0f, 1f, (t - 4.5f) / 3f);

            float armPitch = Mathf.Lerp(Mathf.Lerp(_armHangPitch, 62f, reach), 2f, slump);
            float armOut = Mathf.Lerp(Mathf.Lerp(_armAbduct, 20f, reach), 7f + 2f, slump);
            p.ArmL = p.ArmR = new Vector2(armPitch, armOut);
            p.ElbowL = p.ElbowR = Mathf.Lerp(12f, 16f, slump);
            p.WristL = p.WristR = Mathf.Lerp(-10f * reach, 12f, slump);
            p.Spine.x = Mathf.Lerp(3f + 6f * reach, 22f, slump);
            p.Hips.y = Mathf.Lerp(-0.5f, -2.6f, slump);
            p.ShoulderL = p.ShoulderR = -6f * slump;
            p.Neck.x = 8f * slump;
            p.VoidTilt.x = Mathf.Lerp(10f * reach, 13f, slump);
            p.Look = Mathf.Lerp(1f, 0.35f, slump);

            if (t > 2.2f && t < 4.8f)
            {
                // Outstretched arms tremble with a new offset each frame.
                float tremble = 2.5f;
                add.ArmPitchL = Hash01(_tick * 3 + 1) * tremble * 2f - tremble;
                add.ArmPitchR = Hash01(_tick * 3 + 2) * tremble * 2f - tremble;
            }
            if (t > 7.5f)
            {
                float rock = Mathf.Sin((t - 7.5f) * Mathf.PI * 2f / 7f);
                p.Spine.y = 6f * rock;
                p.VoidSpin = 10f * rock;
            }
            return p;
        }

        /// <summary>
        /// Hug: looms over the locomotive's tail, leaning toward it, arms (IK in TrainGrip) gripping the sides.
        /// Trembles harder as the devour timer nears.
        /// </summary>
        private PoseParams HugPose(float v, ref Additive add)
        {
            PoseParams p = WalkPose(v);
            float grip = _monster.GripProgress;
            float settle = Mathf.SmoothStep(0f, 1f, _monster.StateTime / 1.2f);
            p.Hips.y -= 1.4f * settle;
            p.Spine.x = Mathf.Lerp(p.Spine.x, 28f, settle);
            p.Neck.x = -12f * settle;
            p.VoidTilt.x = 12f * settle + 3f * grip;
            p.Look = 1f;

            float tremble = Mathf.Lerp(0.3f, 2.5f, grip * grip);
            add.Spine.x += (Hash01(_tick * 5 + 3) * 2f - 1f) * tremble;
            add.Spine.z += (Hash01(_tick * 5 + 4) * 2f - 1f) * tremble * 0.6f;
            _crossKick = Mathf.Max(_crossKick, 0.3f + grip);
            return p;
        }

        /// <summary>Lift-off: the torso straightens and the arms carry the train up into the pyramid.</summary>
        private PoseParams DevourPose(float t, ref Additive add)
        {
            float lift = Mathf.SmoothStep(0f, 1f, t / Mathf.Max(0.1f, _monster.DevourDuration * 0.6f));
            PoseParams p = StandPose();
            p.Hips.y = -1.9f + 1.4f * lift;
            p.Spine.x = Mathf.Lerp(28f, 4f, lift);
            p.Neck.x = Mathf.Lerp(-12f, -18f, lift);
            p.VoidTilt.x = Mathf.Lerp(14f, 6f, lift);
            p.Hover = 1.4f;
            p.Look = 0f;
            add.Spine.x += (Hash01(_tick * 7 + 1) * 2f - 1f) * 2f;
            _crossKick = 1.5f;
            return p;
        }

        /// <summary>Train devoured: stands at full height, arms spread, pyramid raised and slowly spinning.</summary>
        private PoseParams DevouredPose(float t)
        {
            float e = Mathf.SmoothStep(0f, 1f, t / 2.5f);
            PoseParams p = StandPose();
            p.Hips.y = Mathf.Lerp(-0.5f, 0f, e);
            p.Spine.x = Mathf.Lerp(4f, -3f, e);
            p.ArmL = p.ArmR = new Vector2(Mathf.Lerp(_armHangPitch, 24f, e), Mathf.Lerp(_armAbduct, 44f, e));
            p.ElbowL = p.ElbowR = 10f;
            p.WristL = p.WristR = -18f * e;
            p.Hover = 1.4f;
            p.VoidSpin = 40f * t;
            p.Look = 0f;
            return p;
        }

        /// <summary>Sated sleep: arms hang, head and pyramid lowered, slow breathing in the torso only.</summary>
        /// <summary>Out of breath: bent over, arms hanging low, the whole torso heaving; still staring at the train.</summary>
        private PoseParams WindedPose(float t)
        {
            float e = Mathf.SmoothStep(0f, 1f, t / 1.5f);
            float breath = Mathf.Sin(t * 2.6f) * e;
            PoseParams p = StandPose();
            p.Hips.y = Mathf.Lerp(-0.5f, -1.2f, e) + 0.25f * breath;
            p.Spine.x = Mathf.Lerp(3f, 28f, e) + 5f * breath;
            p.Neck.x = -14f * e - 3f * breath; // head up toward the train
            p.ShoulderL = p.ShoulderR = 6f * breath;
            p.ArmL = p.ArmR = new Vector2(Mathf.Lerp(_armHangPitch, 12f, e), _armAbduct + 4f * e);
            p.ElbowL = p.ElbowR = Mathf.Lerp(_elbowBend, 6f, e);
            p.VoidTilt.x = 10f * e + 4f * breath;
            p.Hover = _hover + 0.3f * breath;
            p.Look = 1f;
            return p;
        }

        /// <summary>Sprint fatigue telegraph: past half stamina it slumps and starts to heave while walking.</summary>
        private static PoseParams Tired(PoseParams p, float fatigue, float t)
        {
            float k = Mathf.Clamp01((fatigue - 0.5f) / 0.5f);
            if (k <= 0f) return p;
            float breath = Mathf.Sin(t * 3.2f) * k;
            p.Spine.x += 10f * k + 2.5f * breath;
            p.Neck.x -= 6f * k;
            p.Hips.y -= 0.4f * k;
            p.ArmL.x -= 8f * k;
            p.ArmR.x -= 8f * k;
            return p;
        }

        private PoseParams SleepPose(float t)
        {
            float e = Mathf.SmoothStep(0f, 1f, t / 3f);
            PoseParams p = StandPose();
            p.Hips.y = Mathf.Lerp(-0.5f, -1.6f, e);
            p.Spine.x = Mathf.Lerp(3f, 20f, e) + 1.5f * Mathf.Sin(t * 0.5f) * e;
            p.Neck.x = 10f * e;
            p.ShoulderL = p.ShoulderR = -6f * e;
            p.ArmL = p.ArmR = new Vector2(Mathf.Lerp(_armHangPitch, 3f, e), _armAbduct - 1f);
            p.ElbowL = p.ElbowR = Mathf.Lerp(_elbowBend, 12f, e);
            p.WristL = p.WristR = 10f * e;
            p.VoidTilt.x = 14f * e;
            p.Hover = Mathf.Lerp(_hover, 0.15f, e);
            p.Look = 1f - e;
            return p;
        }

        /// <summary>
        /// Grip points on the locomotive's sides (its real transform, since it is airborne in Devour); claws face inward.
        /// Returns 0 when there is no train.
        /// </summary>
        private float TrainGrip(out Vector3 tipL, out Vector3 tipR, out Vector3 clawL, out Vector3 clawR)
        {
            TrainAuthority train = _monster.Train;
            tipL = tipR = default;
            clawL = clawR = Vector3.down;
            if (train == null) return 0f;

            Transform t = train.transform;
            tipL = t.TransformPoint(new Vector3(Left * _trainGripHalfWidth, _trainGripHeight, _trainGripZ));
            tipR = t.TransformPoint(new Vector3(Right * _trainGripHalfWidth, _trainGripHeight, _trainGripZ));
            clawL = (t.right * 0.8f + Vector3.down * 0.6f).normalized;   // left claw points inward (right)
            clawR = (-t.right * 0.8f + Vector3.down * 0.6f).normalized;
            float reach = Mathf.SmoothStep(0f, 1f, _monster.State == PersecutorState.Hug ? _monster.StateTime / 1.2f : 1f);
            return reach;
        }

        /// <summary>Fall: legs together like a spear, arms slowly rising sideways like an inverted crucifix.</summary>
        private PoseParams FallPose(float t)
        {
            float e = Mathf.SmoothStep(0f, 1f, t / 1.5f);
            PoseParams p = StandPose();
            p.Hips = Vector3.zero;
            p.Spine = new Vector3(-4f * e, 0f, 0f);
            p.ArmL = p.ArmR = new Vector2(Mathf.Lerp(_armHangPitch, 26f, e), Mathf.Lerp(_armAbduct, 46f, e));
            p.ElbowL = p.ElbowR = 16f;
            p.WristL = p.WristR = -14f * e;
            p.Look = 0f;
            p.Hover = 1.3f; // pyramid lags upward
            return p;
        }

        /// <summary>Landing: impact on the very first frame (unsmoothed), then a slow rise.</summary>
        private PoseParams LandPose(float t, ref Additive add)
        {
            float duration = Mathf.Max(0.2f, _monster.LandSeconds);
            float k = t < 0.12f ? 1f : 1f - Mathf.SmoothStep(0f, 1f, (t - 0.12f) / (duration - 0.12f));

            PoseParams p = StandPose();
            p.Spine.x = 3f + 18f * k;
            p.Neck.x = -10f * k;
            p.ArmL = p.ArmR = new Vector2(_armHangPitch + 28f * k, _armAbduct + 8f * k);
            p.ElbowL = p.ElbowR = _elbowBend + 26f * k;
            p.WristL = p.WristR = 24f * k;
            p.Look = 0.5f;

            add.Hips.y = -3.2f * k;
            add.Spine.x = 6f * k;
            return p;
        }

        /// <summary>Wall climb: hands and spikes grip the facade plane and stay put while the body moves up.</summary>
        private PoseParams ClimbPose(TrainPath path, PersecutorLegPlan plan, float h,
            out Vector3 handL, out Vector3 handR, out Vector3 clawDir)
        {
            float cycle = h / _climbStroke;
            float wallS = plan.WallOffset - 0.6f;
            float baseY = path.GetPosition(wallS).y;

            handL = WallGrip(path, wallS, baseY, cycle, 0f, 0.38f, _climbReach, Left, 2.4f, 2.2f);
            handR = WallGrip(path, wallS, baseY, cycle, 0.5f, 0.38f, _climbReach, Right, 2.4f, 2.2f);
            clawDir = (Vector3.down * 0.6f + transform.forward * 0.8f).normalized;

            // Pull-up: pelvis slightly higher when both hands hold.
            float pull = 0.5f + 0.5f * Mathf.Cos(cycle * Mathf.PI * 4f);
            PoseParams p = StandPose();
            p.Hips = new Vector3(0f, -0.8f + 0.5f * pull, 0.9f);
            p.Spine = new Vector3(6f, 0f, 0f);
            p.Neck.x = -16f;
            p.Look = 0f;
            return p;
        }

        /// <summary>Mantle: palms on the edge, torso bends over it, then stands up.</summary>
        private PoseParams MantlePose(TrainPath path, PersecutorLegPlan plan, float t,
            out Vector3 handL, out Vector3 handR, out Vector3 clawDir, out float ikWeight)
        {
            Vector3 right = transform.right;
            Vector3 edge = path.GetPosition(plan.WallOffset + 1.2f) + Vector3.up * plan.RoofHeight;
            handL = edge + right * (Left * 2.6f);
            handR = edge + right * (Right * 2.6f);
            clawDir = (Vector3.down + transform.forward * 0.2f).normalized;
            ikWeight = 1f - Mathf.SmoothStep(0f, 1f, (t - 0.68f) / 0.22f);

            float bend = Mathf.Sin(Mathf.PI * Mathf.Clamp01((t - 0.1f) / 0.8f));
            PoseParams p = StandPose();
            p.Hips = new Vector3(0f, -0.5f - 1.6f * bend, 0f);
            p.Spine = new Vector3(3f + 42f * bend, 0f, 0f);
            p.Neck.x = Mathf.Lerp(-18f, 0f, t);
            p.Look = Mathf.SmoothStep(0f, 1f, (t - 0.6f) / 0.4f);
            return p;
        }

        private float StepLength(float v) => Mathf.Clamp(_stepBase + _stepPerSpeed * v, 3f, _stepMax);

        /// <summary>
        /// Cycle phase is driven by distance traveled, not time, so steps always match body travel.
        /// When stopped, an airborne foot finishes landing and no new one lifts.
        /// </summary>
        private void TickGait(TrainPath path, float s, float h, float v, float dt, ref Additive add)
        {
            // Signed speed: backing up uses the same gait with steps placed backward.
            float ds = s - _lastOffset;
            if (Mathf.Abs(ds) > 60f) ds = 0f;
            _lastOffset = s;

            float speed = Mathf.Abs(v);
            float stepLen = StepLength(speed);
            bool moving = speed > 0.08f;
            if (moving) _phase += Mathf.Abs(ds) / (2f * stepLen);
            else if (_footL.Swinging || _footR.Swinging) _phase += dt * 0.6f;
            _phase = Mathf.Repeat(_phase, 1f);

            float sw = _swingFraction;
            TickFoot(ref _footL, path, s, h, stepLen, Mathf.Repeat(_phase, 1f), sw, Left, moving, v);
            TickFoot(ref _footR, path, s, h, stepLen, Mathf.Repeat(_phase - 0.5f, 1f), sw, Right, moving, v);

            float weight = Mathf.Clamp01(speed / 1.5f);
            if (weight <= 0f) return;

            // u = progress from the last spike impact to the next (impacts at phase sw and sw + 0.5).
            float sincePlant = Mathf.Repeat(_phase - sw, 1f);
            float u = Mathf.Repeat(sincePlant * 2f, 1f);
            float supportSide = sincePlant < 0.5f ? Left : Right;
            float bob = _bob + 0.05f * speed;

            add.Hips.y += weight * (-bob * (0.5f + 0.5f * Mathf.Cos(2f * Mathf.PI * u)) - _impactDip * Mathf.Max(0f, 1f - u * 6f));
            add.Hips.x += weight * supportSide * _sway * Mathf.Sin(Mathf.PI * u);
            float yaw = _pelvisYaw * Mathf.Cos(2f * Mathf.PI * (_phase - sw));
            add.HipsRot.y += weight * yaw;
            add.HipsRot.z += weight * supportSide * _pelvisRoll * Mathf.Sin(Mathf.PI * u); // support side higher
            add.Spine.y += weight * -0.7f * yaw;
            add.Spine.x += weight * 2.2f * Mathf.Max(0f, 1f - u * 4f); // heavy nod on impact

            float lag = 0.08f;
            float swing = _armSwing * weight;
            add.ArmPitchL += -swing * Mathf.Cos(2f * Mathf.PI * (_phase - sw - lag));
            add.ArmPitchR += swing * Mathf.Cos(2f * Mathf.PI * (_phase - sw - lag));
            add.Elbow += weight * 5f * Mathf.Max(0f, 1f - u * 3f); // forearms catch up to the impact
        }

        private void TickFoot(ref Foot foot, TrainPath path, float s, float h, float stepLen, float p, float sw,
            float side, bool moving, float v)
        {
            if (!foot.Valid) foot = PlantedAt(GroundPoint(path, s, side, h));

            bool inWindow = p < sw;
            if (inWindow && !foot.Swinging && moving)
            {
                foot.Swinging = true;
                foot.From = foot.Plant;
            }
            if (!foot.Swinging) return;

            float u = Mathf.Clamp01(p / sw);
            float dir = v < 0f ? -1f : 1f;
            float lead = moving ? (1f - u) * sw * 2f * stepLen + 0.5f * stepLen : 0.3f;
            Vector3 target = GroundPoint(path, s + dir * lead, side, h);

            if (!inWindow)
            {
                foot.Swinging = false;
                foot.Plant = target;
                RaiseFootfall(target, Mathf.Abs(v) > 9f ? 1.6f : 1f);
                return;
            }
            foot.Plant = target; // while airborne, Plant holds the landing target
        }

        private void ApplyBody(in PoseParams p, in Additive add, float lookYaw)
        {
            _hips.position = transform.TransformPoint(_restHipsLocal + p.Hips + add.Hips);
            Rotate(_hips, p.HipsRot + add.HipsRot);

            Vector3 spine = p.Spine + add.Spine + new Vector3(0f, lookYaw * 0.2f, 0f);
            Rotate(_spine, spine * 0.3f);
            if (_chest != null) Rotate(_chest, spine * 0.3f);
            if (_upperChest != null) Rotate(_upperChest, spine * 0.4f);

            // Clavicle: at most 6 deg up (crosses hit the pyramid), free downward.
            if (_shoulderL != null) Rotate(_shoulderL, new Vector3(0f, 0f, Left * Mathf.Min(6f, p.ShoulderL)));
            if (_shoulderR != null) Rotate(_shoulderR, new Vector3(0f, 0f, Right * Mathf.Min(6f, p.ShoulderR)));
        }

        private void ApplyArms(in PoseParams p, in Additive add, bool ik, float ikWeight,
            Vector3 tipL, Vector3 tipR, Vector3 clawDirL, Vector3 clawDirR)
        {
            PoseArm(_armL, Left, p.ArmL.x + add.ArmPitchL, p.ArmL.y, p.ElbowL + add.Elbow, p.WristL,
                ik ? ikWeight : 0f, tipL, clawDirL);
            PoseArm(_armR, Right, p.ArmR.x + add.ArmPitchR, p.ArmR.y, p.ElbowR + add.Elbow, p.WristR,
                ik ? ikWeight : 0f, tipR, clawDirR);
        }

        /// <summary>Angle-based FK (forward/outward/elbow/wrist), blended with IK to the claw tip when ikWeight &gt; 0.</summary>
        private void PoseArm(in Limb arm, float side, float pitch, float abduct, float elbow, float wrist,
            float ikWeight, Vector3 tipTarget, Vector3 clawDir)
        {
            abduct = Mathf.Clamp(abduct, 6f, 50f);
            Vector3 upperDir = CharDir(Quaternion.AngleAxis(-pitch, Vector3.right) * Quaternion.AngleAxis(side * abduct, Vector3.forward) * Vector3.down);
            Vector3 shoulder = arm.A.position;
            Vector3 elbowPos = shoulder + upperDir * arm.LenA;

            // Ground-length arms bend at the elbow when crouching instead of stabbing claws into the ground.
            float floor = transform.position.y + _clawClearance + arm.LenC;
            Vector3 foreDir = default;
            for (int i = 0; i < 10; i++)
            {
                foreDir = CharDir(Quaternion.AngleAxis(-(pitch + elbow), Vector3.right) * Quaternion.AngleAxis(side * (abduct - 4f), Vector3.forward) * Vector3.down);
                if (ikWeight > 0f || elbowPos.y + foreDir.y * arm.LenB >= floor) break;
                elbow += 6f;
            }
            Vector3 wristPos = elbowPos + foreDir * arm.LenB;

            if (ikWeight > 0f)
            {
                Vector3 wristTarget = tipTarget - clawDir * arm.LenC;
                Vector3 pole = CharDir(new Vector3(side * 1f, -0.3f, -1f));
                Vector3 elbowIk = TwoBone(shoulder, wristTarget, arm.LenA, arm.LenB, pole);
                elbowPos = Vector3.Lerp(elbowPos, elbowIk, ikWeight);
                Vector3 wristIk = elbowIk + (wristTarget - elbowIk).normalized * arm.LenB;
                wristPos = Vector3.Lerp(wristPos, wristIk, ikWeight);
            }

            Aim(arm.A, arm.B, elbowPos);
            Aim(arm.B, arm.C, wristPos);
            if (ikWeight > 0f)
            {
                Vector3 ikTip = arm.C.position + clawDir * arm.LenC;
                Aim(arm.C, arm.Tip, Vector3.Lerp(arm.Tip.position, ikTip, ikWeight));
            }
            else if (Mathf.Abs(wrist) > 0.01f)
            {
                Rotate(arm.C, new Vector3(-wrist, 0f, 0f));
            }
        }

        private void ApplyLegs(PersecutorState state, TrainPath path, PersecutorLegPlan plan, float s, float h, float stateTime)
        {
            Vector3 tipL, tipR, dirL, dirR;
            Vector3 down = Vector3.down;
            Vector3 back = -transform.forward;

            switch (state)
            {
                case PersecutorState.Climb:
                {
                    float cycle = h / _climbStroke;
                    float wallS = plan.WallOffset - 0.4f;
                    float baseY = path.GetPosition(wallS).y;
                    tipL = WallGrip(path, wallS, baseY, cycle, 0.22f, 0.36f, _climbFootHeight, Left, 1.3f, 1.5f);
                    tipR = WallGrip(path, wallS, baseY, cycle, 0.72f, 0.36f, _climbFootHeight, Right, 1.3f, 1.5f);
                    dirL = dirR = (down * 0.55f + transform.forward * 0.85f).normalized;
                    _footL = PlantedAt(tipL);
                    _footR = PlantedAt(tipR);
                    break;
                }

                case PersecutorState.Mantle:
                {
                    float t = Mathf.Clamp01(stateTime / _monster.MantleSeconds);
                    float startCycle = (plan.RoofHeight - _monster.MantleRise) / _climbStroke;
                    float wallS = plan.WallOffset - 0.4f;
                    float baseY = path.GetPosition(wallS).y;
                    Vector3 wallL = WallGrip(path, wallS, baseY, startCycle, 0.22f, 0.36f, _climbFootHeight, Left, 1.3f, 1.5f);
                    Vector3 wallR = WallGrip(path, wallS, baseY, startCycle, 0.72f, 0.36f, _climbFootHeight, Right, 1.3f, 1.5f);
                    float roofS = plan.WallOffset + _monster.MantleForward;
                    Vector3 roofL = GroundPoint(path, roofS + 1.5f, Left, plan.RoofHeight);
                    Vector3 roofR = GroundPoint(path, roofS - 1.5f, Right, plan.RoofHeight);
                    tipL = Arc(wallL, roofL, Mathf.Clamp01((t - 0.35f) / 0.27f), 4f);
                    tipR = Arc(wallR, roofR, Mathf.Clamp01((t - 0.5f) / 0.3f), 4f);
                    float onRoofL = Mathf.Clamp01((t - 0.35f) / 0.27f);
                    float onRoofR = Mathf.Clamp01((t - 0.5f) / 0.3f);
                    Vector3 wallDir = (down * 0.55f + transform.forward * 0.85f).normalized;
                    dirL = Vector3.Slerp(wallDir, down, onRoofL);
                    dirR = Vector3.Slerp(wallDir, down, onRoofR);
                    _footL = PlantedAt(onRoofL >= 1f ? roofL : tipL);
                    _footR = PlantedAt(onRoofR >= 1f ? roofR : tipR);
                    break;
                }

                case PersecutorState.Fall:
                {
                    tipL = transform.TransformPoint(new Vector3(Left * 0.75f, -0.3f, 0.6f));
                    tipR = transform.TransformPoint(new Vector3(Right * 0.75f, -0.3f, 0.2f));
                    dirL = dirR = down;
                    _footL = PlantedAt(tipL);
                    _footR = PlantedAt(tipR);
                    break;
                }

                default:
                {
                    float stepLen = StepLength(Mathf.Abs(_monster.Speed));
                    tipL = FootTip(_footL, _phase, path, stepLen, out dirL);
                    tipR = FootTip(_footR, Mathf.Repeat(_phase - 0.5f, 1f), path, stepLen, out dirR);
                    break;
                }
            }

            PoseLeg(_legL, tipL, dirL);
            PoseLeg(_legR, tipR, dirR);
        }

        /// <summary>Spike tip: the plant point in support; an arc during swing.</summary>
        private Vector3 FootTip(in Foot foot, float p, TrainPath path, float stepLen, out Vector3 spikeDir)
        {
            spikeDir = Vector3.down;
            if (!foot.Swinging) return foot.Plant;

            float u = Mathf.Clamp01(p / _swingFraction);
            float lift = _liftBase + _liftPerStep * stepLen;
            // Barely any trailing: the leg swings like a stilt, not a runner's kick-back.
            float trail = 10f * Mathf.Sin(Mathf.PI * u) - 10f * Mathf.SmoothStep(0f, 1f, (u - 0.6f) / 0.4f);
            spikeDir = Quaternion.AngleAxis(trail, transform.right) * Vector3.down;
            return Arc(foot.From, foot.Plant, u, lift);
        }

        private void PoseLeg(in Limb leg, Vector3 tip, Vector3 spikeDir)
        {
            Vector3 ankle = tip - spikeDir.normalized * leg.LenC;
            Vector3 knee = TwoBone(leg.A.position, ankle, leg.LenA, leg.LenB, transform.forward);
            Aim(leg.A, leg.B, knee);
            Aim(leg.B, leg.C, ankle);
            Aim(leg.C, leg.Tip, tip);
        }

        /// <summary>
        /// The head blends between following the neck and staying world-level (_headKeepLevel). The pyramid (Void)
        /// stays level, faces the train, bobs, and tilts/turns per pose.
        /// </summary>
        private void ApplyHead(in PoseParams p, float lookYaw, TrainPath path)
        {
            Rotate(_neck, new Vector3(p.Neck.x * 0.5f, lookYaw * 0.3f, 0f));

            Quaternion follow = _head.rotation;
            Quaternion level = transform.rotation * Quaternion.Euler(p.Neck.x * 0.5f, lookYaw, 0f) * _restHeadChar;
            _head.rotation = Quaternion.Slerp(follow, level, _headKeepLevel);

            _void.localPosition = _restVoidLocalPos;
            _void.localRotation = _restVoidLocalRot;
            float breath = 0.5f - 0.5f * Mathf.Cos(_time * 2f * Mathf.PI / _hoverPeriod);
            _void.position += Vector3.up * Mathf.Clamp(p.Hover * (0.35f + 0.65f * breath), 0f, 1.4f);

            float pitchToTrain = LookPitch(path, p.Look);
            Quaternion yaw = Quaternion.Euler(0f, transform.eulerAngles.y + lookYaw + p.VoidSpin, 0f);
            Quaternion tilt = Quaternion.Euler(Mathf.Clamp(p.VoidTilt.x + pitchToTrain, -15f, 15f), 0f, Mathf.Clamp(p.VoidTilt.z, -10f, 10f));
            _void.rotation = yaw * tilt * _restVoidChar;
        }

        private void ApplyCrosses(float dt)
        {
            _crossKick *= Mathf.Exp(-_shudderDamping * dt);
            for (int i = 0; i < _crosses.Length; i++)
            {
                float ph = i * 1.7f;
                float a = _shudderDeg * _crossKick * Mathf.Sin(2f * Mathf.PI * _shudderHz * _time + ph);
                float b = 0.6f * _shudderDeg * _crossKick * Mathf.Cos(2f * Mathf.PI * _shudderHz * 1.37f * _time + ph);
                _crosses[i].localRotation = _crossRest[i] * Quaternion.Euler(a, 0f, b);
            }
        }

        private bool TryGetTrainPoint(TrainPath path, out Vector3 point)
        {
            TrainAuthority train = _monster.Train;
            point = default;
            if (train == null) return false;
            point = path.GetPosition(train.CurrentPathOffset) + Vector3.up * 4f;
            return true;
        }

        private float LookYaw(TrainPath path, float weight)
        {
            if (weight <= 0f || !TryGetTrainPoint(path, out Vector3 train)) return 0f;
            Vector3 to = train - _head.position;
            float distance = to.magnitude;
            to.y = 0f;
            if (to.sqrMagnitude < 1f) return 0f;
            float fade = 1f - Mathf.InverseLerp(_lookRange * 0.7f, _lookRange, distance);
            float yaw = Vector3.SignedAngle(transform.forward, to, Vector3.up);
            return Mathf.Clamp(yaw, -_lookYawMax, _lookYawMax) * weight * fade;
        }

        private float LookPitch(TrainPath path, float weight)
        {
            if (weight <= 0f || !TryGetTrainPoint(path, out Vector3 train)) return 0f;
            Vector3 to = train - _void.position;
            float flat = new Vector2(to.x, to.z).magnitude;
            if (flat < 1f) return 0f;
            // Positive pitch = forward-down: the pyramid tilts toward a train below.
            float pitch = -Mathf.Atan2(to.y, flat) * Mathf.Rad2Deg;
            return Mathf.Clamp(pitch * 0.5f, -8f, 10f) * weight;
        }

        private void ResetRig()
        {
            for (int i = 0; i < _bones.Length; i++)
                _bones[i].SetLocalPositionAndRotation(_restPos[i], _restRot[i]);
        }

        /// <summary>Rotates a bone around character axes (degrees: x pitch, y yaw, z roll).</summary>
        private void Rotate(Transform bone, Vector3 euler)
        {
            if (euler.sqrMagnitude < 1e-6f) return;
            Quaternion root = transform.rotation;
            bone.rotation = root * Quaternion.Euler(euler) * Quaternion.Inverse(root) * bone.rotation;
        }

        private Vector3 CharDir(Vector3 local) => transform.TransformDirection(local).normalized;

        private static void Aim(Transform bone, Transform child, Vector3 target)
        {
            Vector3 from = child.position - bone.position;
            Vector3 to = target - bone.position;
            if (from.sqrMagnitude < 1e-6f || to.sqrMagnitude < 1e-6f) return;
            bone.rotation = Quaternion.FromToRotation(from, to) * bone.rotation;
        }

        /// <summary>Analytic two-bone IK: returns the knee/elbow position for a target and pole.</summary>
        private static Vector3 TwoBone(Vector3 root, Vector3 target, float a, float b, Vector3 pole)
        {
            Vector3 d = target - root;
            float dist = Mathf.Clamp(d.magnitude, Mathf.Abs(a - b) + 1e-3f, (a + b) * 0.999f);
            Vector3 dir = d.sqrMagnitude > 1e-8f ? d.normalized : Vector3.down;
            float cos = Mathf.Clamp((a * a + dist * dist - b * b) / (2f * a * dist), -1f, 1f);
            float sin = Mathf.Sqrt(1f - cos * cos);
            Vector3 bend = Vector3.ProjectOnPlane(pole, dir);
            if (bend.sqrMagnitude < 1e-6f) bend = Vector3.ProjectOnPlane(Vector3.forward, dir);
            return root + dir * (a * cos) + bend.normalized * (a * sin);
        }

        private Vector3 GroundPoint(TrainPath path, float offset, float side, float height)
        {
            Vector3 rail = path.GetPosition(offset);
            Vector3 right = path.GetRotation(offset) * Vector3.right;
            right.y = 0f;
            return rail + right.normalized * (side * _footSpread) + Vector3.up * height;
        }

        /// <summary>
        /// Facade grip for a limb whose swing window is [start, start + width) in the climb cycle. Stateless:
        /// the k-th grip is where the root was at the end of the k-th swing, plus reach; swings arc out from the wall.
        /// </summary>
        private Vector3 WallGrip(TrainPath path, float wallS, float baseY, float cycle, float start, float width,
            float reach, float side, float halfWidth, float arcOut)
        {
            float c = cycle - start;
            float n = Mathf.Floor(c);
            float u = c - n;
            Vector3 wall = path.GetPosition(wallS);
            Vector3 right = transform.right;

            Vector3 Grip(float k) => new Vector3(wall.x, baseY + (k + start + width) * _climbStroke + reach, wall.z) + right * (side * halfWidth);

            if (u >= width) return Grip(n);
            float t = u / width;
            Vector3 p = Vector3.Lerp(Grip(n - 1f), Grip(n), Mathf.SmoothStep(0f, 1f, t));
            return p - transform.forward * (arcOut * Mathf.Sin(Mathf.PI * t));
        }

        private static Vector3 Arc(Vector3 from, Vector3 to, float u, float lift)
        {
            u = Mathf.Clamp01(u);
            return Vector3.Lerp(from, to, Mathf.SmoothStep(0f, 1f, u)) + Vector3.up * (lift * Mathf.Sin(Mathf.PI * u));
        }

        private static Foot PlantedAt(Vector3 point) => new() { Plant = point, From = point, Swinging = false, Valid = true };

        private void RaiseFootfall(Vector3 point, float strength)
        {
            _crossKick = Mathf.Max(_crossKick, Mathf.Min(1.5f, strength * 0.6f));
            Footfall?.Invoke(point, strength);
        }

        private static float Hash01(int n)
        {
            unchecked
            {
                uint x = (uint)n * 2654435761u;
                x ^= x >> 15;
                x *= 2246822519u;
                x ^= x >> 13;
                return (x & 0xFFFFFF) / (float)0x1000000;
            }
        }

        private static Transform FindDeep(Transform root, string boneName)
        {
            if (root == null) return null;
            if (root.name == boneName) return root;
            foreach (Transform child in root)
            {
                Transform found = FindDeep(child, boneName);
                if (found != null) return found;
            }
            return null;
        }
    }
}
