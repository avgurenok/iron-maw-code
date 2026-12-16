using Avgurenok.API;
using System;
using UnityEngine;
using UnityEngine.Serialization;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The owl's body on every machine, derived from the replicated brain (OwlMonster); nothing here is networked.
    /// - Clips: chosen from the state, crossfaded by code (the controller has no transitions). The Animator steps on the
    ///   retro clock like every character, but runs every frame from the dive/skim to the pull-up: the strike must read
    ///   smoothly and its contact frame (0.5 s into DiveStrike/SkimStrike) must land exactly on the impact.
    /// - Strike on clients: this child is placed from the strike plan on the shared clock, not from the interpolated
    ///   NetworkTransform, so the owl arrives exactly when the victim's machine judges the hit. The server needs no offset.
    /// - Head: the neck chain turns so the face looks straight at the target (into the camera on the target's own
    ///   machine), every frame, over the stepped pose.
    /// - Body collider: always on, so a harpoon can hit the owl in flight; the knife is gated by OwlMonster.IsVulnerable.
    /// </summary>
    [DefaultExecutionOrder(100)]
    public class OwlVisual : MonoBehaviour
    {
        [SerializeField, RequiredValue] private OwlMonster _owl;
        [SerializeField, RequiredValue] private Animator _animator;
        [Tooltip("Body collider: the harpoon hits it any time; the knife only lands while the owl is vulnerable.")]
        [FormerlySerializedAs("_knifeCollider")]
        [SerializeField] private Collider _bodyCollider;
        [Tooltip("Renderer used for visibility culling of the stepped animation.")]
        [SerializeField] private Renderer _visibilityProbe;

        [Header("Clips")]
        [SerializeField, Min(0f)] private float _crossFadeSeconds = 0.22f;
        [Tooltip("Yaw rate (°/s) that switches Glide to a banked glide.")]
        [SerializeField, Min(1f)] private float _bankYawRate = 18f;
        [Tooltip("Contact frame of DiveStrike/SkimStrike (s into the clip).")]
        [SerializeField, Min(0.05f)] private float _strikeContactSeconds = 0.5f;
        [Tooltip("After the impact the grab follow-through plays this long before the owl rises into a low hover (s).")]
        [SerializeField, Min(0f)] private float _graspHoldSeconds = 0.3f;
        [Tooltip("Flap clip length: one flap sound per cycle (s).")]
        [SerializeField, Min(0.1f)] private float _flapCycleSeconds = 1.667f;

        [Header("Head look")]
        [Tooltip("Neck1, Neck2, Head.")]
        [SerializeField] private Transform[] _lookBones;
        [Tooltip("Share of the remaining turn each bone takes, root to tip; the last must be 1 to look exactly.")]
        [SerializeField] private float[] _lookShares = { 0.25f, 0.45f, 1f };
        [Tooltip("Head bone axis that points out of the face, in the head's local space (bind pose).")]
        [SerializeField] private Vector3 _headForwardLocal = new(0f, 0.994f, -0.105f);
        [SerializeField, Min(0.1f)] private float _lookBlendSpeed = 6f;
        [Tooltip("With no target, the owl watches the nearest living player within this range (m).")]
        [SerializeField, Min(0f)] private float _idleLookRange = 80f;
        [SerializeField, Range(0f, 1f)] private float _idleLookWeight = 0.7f;
        [SerializeField, Min(0.1f)] private float _victimEyeHeight = 1.6f;

        [Header("Strike on clients")]
        [SerializeField, Min(0.01f)] private float _planBlendIn = 0.12f;
        [SerializeField, Min(0.01f)] private float _planBlendOut = 0.35f;

        [Header("Attack stance (reads as 'sidestep' vs 'crouch')")]
        [Tooltip("Dive lock: nose-up rear (negative = nose up, deg). The owl rises and rears: it will come from above, so step aside.")]
        [SerializeField] private float _diveLockPitch = -24f;
        [SerializeField, Min(0f)] private float _diveLockLift = 1.6f;
        [SerializeField, Min(0f)] private float _diveLockBob = 0.7f;
        [Tooltip("Dive approach: extra nose-down so the stoop is a vertical arrow (deg).")]
        [SerializeField] private float _diveStoopPitch = 32f;
        [Tooltip("Skim lock: leans flat forward and sinks with quick low dips, as if ducking. Duck too.")]
        [SerializeField] private float _skimLockPitch = 16f;
        [SerializeField, Min(0f)] private float _skimLockSink = 0.3f;
        [SerializeField, Min(0f)] private float _skimLockBob = 0.2f;
        [SerializeField, Min(0f)] private float _skimGlidePitch = 8f;
        [SerializeField, Min(0.1f)] private float _stanceBlendSpeed = 7f;

        private float _stancePitch;
        private float _stanceLift;

        private static readonly int Glide = Animator.StringToHash("Glide");
        private static readonly int GlideBankL = Animator.StringToHash("GlideBankL");
        private static readonly int GlideBankR = Animator.StringToHash("GlideBankR");
        private static readonly int Flap = Animator.StringToHash("Flap");
        private static readonly int Hover = Animator.StringToHash("Hover");
        private static readonly int DiveEnter = Animator.StringToHash("DiveEnter");
        private static readonly int DiveLoop = Animator.StringToHash("DiveLoop");
        private static readonly int DiveStrike = Animator.StringToHash("DiveStrike");
        private static readonly int SkimEnter = Animator.StringToHash("SkimEnter");
        private static readonly int SkimLoop = Animator.StringToHash("SkimLoop");
        private static readonly int SkimStrike = Animator.StringToHash("SkimStrike");
        private static readonly int PullUp = Animator.StringToHash("PullUp");
        private static readonly int Feint = Animator.StringToHash("Feint");
        private static readonly int Hit = Animator.StringToHash("Hit");
        private static readonly int Death = Animator.StringToHash("Death");

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private Quaternion[] _posedLocal;
        private bool _poseCached;
        private int _shownClip;
        private ushort _shownPlanId;
        private float _planWeight;
        private float _lookWeight;
        private float _yawRate;
        private float _lastYaw;
        private float _flapTimer;
        private Vector3 _bodyCenterLocal = new(0f, 1.9f, 0.4f);

        /// <summary>Middle of the body in world space (blood, sounds).</summary>
        public Vector3 BodyCenter => transform.TransformPoint(_bodyCenterLocal);

        private void Awake()
        {
            if (_animator != null) _animator.enabled = false;
            _posedLocal = new Quaternion[_lookBones != null ? _lookBones.Length : 0];
            _lastYaw = transform.eulerAngles.y;
        }

        private void LateUpdate()
        {
            if (_owl == null || !_owl.IsSpawned) return;
            float dt = Time.deltaTime;

            PlaceFromPlan(dt);
            TrackYawRate(dt);
            Animate(dt);
            LookAtTarget(dt);
        }

        /// <summary>Distance from a world point to the owl's body collider (0 inside); infinity without one.</summary>
        public float DistanceToBody(Vector3 point)
        {
            if (_bodyCollider == null || !_bodyCollider.enabled) return float.PositiveInfinity;
            return Vector3.Distance(point, _bodyCollider.ClosestPoint(point));
        }

        private void PlaceFromPlan(float dt)
        {
            OwlState state = _owl.State;
            OwlStrikePlan plan = _owl.Plan;
            bool planDriven = !_owl.IsServer && plan.IsValid && state is OwlState.Strike or OwlState.Recover or OwlState.Flinch;

            _planWeight = Mathf.MoveTowards(_planWeight, planDriven ? 1f : 0f, dt / (planDriven ? _planBlendIn : _planBlendOut));
            if (_planWeight <= 0f)
            {
                ApplyStance(dt, state);
                return;
            }

            OwlMonster.PlanPose(plan, _owl.Now, out Vector3 position, out Quaternion rotation);
            Transform root = transform.parent;
            transform.SetPositionAndRotation(
                Vector3.Lerp(root.position, position, _planWeight),
                Quaternion.Slerp(root.rotation, rotation, _planWeight));
        }

        /// <summary>Exaggerates the pose of each attack type so the answer is readable at 32 m: high rearing owl = step aside, low ducking owl = crouch.</summary>
        private void ApplyStance(float dt, OwlState state)
        {
            bool dive = _owl.Attack == OwlAttack.Dive;
            float age = _owl.StateAge;
            float pitch = 0f;
            float lift = 0f;
            switch (state)
            {
                case OwlState.Lock when dive:
                    pitch = _diveLockPitch;
                    lift = _diveLockLift + Mathf.Sin(age * 5.5f) * _diveLockBob;
                    break;
                case OwlState.Lock:
                    pitch = _skimLockPitch;
                    lift = -_skimLockSink + Mathf.Sin(age * 13f) * _skimLockBob;
                    break;
                case OwlState.Dive when dive:
                    pitch = _diveStoopPitch;
                    break;
                case OwlState.Skim when !dive:
                    pitch = _skimGlidePitch;
                    break;
            }

            float k = 1f - Mathf.Exp(-_stanceBlendSpeed * dt);
            _stancePitch = Mathf.Lerp(_stancePitch, pitch, k);
            _stanceLift = Mathf.Lerp(_stanceLift, lift, k);

            Transform root = transform.parent;
            transform.localPosition = root != null ? root.InverseTransformVector(Vector3.up * _stanceLift) : Vector3.zero;
            transform.localRotation = Quaternion.Euler(_stancePitch, 0f, 0f);
        }

        private void TrackYawRate(float dt)
        {
            if (dt <= 0f) return;
            float yaw = transform.eulerAngles.y;
            float rate = Mathf.DeltaAngle(_lastYaw, yaw) / dt;
            _lastYaw = yaw;
            _yawRate = Mathf.Lerp(_yawRate, rate, 1f - Mathf.Exp(-4f * dt));
        }

        private void Animate(float dt)
        {
            if (_animator == null) return;

            OwlState state = _owl.State;
            float age = _owl.StateAge;
            int clip = ClipFor(state, age);
            bool strike = state == OwlState.Strike;
            bool smooth = state is OwlState.Dive or OwlState.Skim or OwlState.Strike or OwlState.Recover or OwlState.Flinch;
            float rate = 1f;

            if (strike)
            {
                // A long window keeps the dive/skim loop, then the strike clip runs at normal speed into the contact;
                // a window shorter than the clip's lead-in plays it faster. Either way contact lands on the impact.
                OwlStrikePlan plan = _owl.Plan;
                float window = Mathf.Max(0.05f, plan.Window);
                float loopPart = Mathf.Max(0f, window - _strikeContactSeconds);
                float elapsed = Mathf.Max(0f, (float)(_owl.Now - plan.CommitTime));
                rate = Mathf.Max(1f, _strikeContactSeconds / window);
                if (elapsed < loopPart)
                {
                    clip = plan.Attack == OwlAttack.Dive ? DiveLoop : SkimLoop;
                    rate = 1f;
                    if (clip != _shownClip)
                    {
                        _shownClip = clip;
                        _animator.CrossFadeInFixedTime(clip, _crossFadeSeconds);
                    }
                }
                else if (plan.Id != _shownPlanId || _shownClip != clip)
                {
                    // Start mid-clip if the plan arrived late, so the contact frame still lands on the impact.
                    _shownPlanId = plan.Id;
                    _shownClip = clip;
                    _animator.CrossFadeInFixedTime(clip, 0.08f, 0, (elapsed - loopPart) * rate);
                }
            }
            else if (clip != 0 && clip != _shownClip)
            {
                _shownClip = clip;
                _animator.CrossFadeInFixedTime(clip, _crossFadeSeconds);
            }

            if (clip == Flap)
            {
                _flapTimer -= dt;
                if (_flapTimer <= 0f)
                {
                    _flapTimer = _flapCycleSeconds;
                    _owl.PlayFlap(BodyCenter);
                }
            }
            else _flapTimer = 0.2f;

            if (smooth)
            {
                _animator.Update(dt * rate);
                CachePose();
                return;
            }
            if (!RetroAnimationClock.Ticked) return;
            if (_visibilityProbe != null && !_visibilityProbe.isVisible) return;
            _animator.Update(RetroAnimationClock.StepDeltaTime);
            CachePose();
        }

        private int ClipFor(OwlState state, float age) => state switch
        {
            OwlState.Arrive => age < 2.5f ? Flap : GlideClip(),
            OwlState.Circle => GlideClip(),
            OwlState.Approach => Flap,
            OwlState.Lock => Hover,
            OwlState.Dive => age < _owl.EnterSeconds ? DiveEnter : DiveLoop,
            OwlState.Skim => age < _owl.EnterSeconds ? SkimEnter : SkimLoop,
            OwlState.Strike => _owl.Plan.Attack == OwlAttack.Dive ? DiveStrike : SkimStrike,
            // The grab plays out, then the owl hangs low over the spot, alive and searching, instead of a frozen last frame.
            OwlState.Recover => age < _graspHoldSeconds && LandedFromStrike ? 0 : Hover,
            OwlState.Flinch => Hit,
            OwlState.Feint => Feint,
            OwlState.PullUp => PullUp,
            OwlState.Leave => Flap,
            OwlState.Dead => Death,
            _ => Glide,
        };

        /// <summary>Recover began at the impact (the grab plays out), not after a knife flinch. Wounds persist now.</summary>
        private bool LandedFromStrike => Mathf.Abs((float)(_owl.StateSince - _owl.Plan.ImpactTime)) < 0.3f;

        private int GlideClip()
        {
            if (_yawRate > _bankYawRate) return GlideBankR;
            if (_yawRate < -_bankYawRate) return GlideBankL;
            return Glide;
        }

        // The Animator only writes bones when updated; the look is reapplied over this cached pose every frame.
        private void CachePose()
        {
            for (int i = 0; i < _posedLocal.Length; i++)
                if (_lookBones[i] != null) _posedLocal[i] = _lookBones[i].localRotation;
            _poseCached = true;
        }

        private void LookAtTarget(float dt)
        {
            if (_lookBones == null || _lookBones.Length == 0 || !_poseCached) return;
            for (int i = 0; i < _lookBones.Length; i++)
                if (_lookBones[i] != null) _lookBones[i].localRotation = _posedLocal[i];

            bool hasPoint = TryLookPoint(out Vector3 point, out float weight);
            _lookWeight = Mathf.MoveTowards(_lookWeight, hasPoint ? weight : 0f, _lookBlendSpeed * dt);
            if (_lookWeight <= 0.001f) return;

            Transform head = _lookBones[_lookBones.Length - 1];
            if (head == null) return;
            for (int i = 0; i < _lookBones.Length; i++)
            {
                Transform bone = _lookBones[i];
                if (bone == null) continue;
                Vector3 face = head.rotation * _headForwardLocal;
                Vector3 wanted = point - head.position;
                if (wanted.sqrMagnitude < 0.01f) return;
                Quaternion turn = Quaternion.FromToRotation(face, wanted);
                float share = i < _lookShares.Length ? _lookShares[i] : 1f;
                bone.rotation = Quaternion.Slerp(Quaternion.identity, turn, share * _lookWeight) * bone.rotation;
            }
        }

        private bool TryLookPoint(out Vector3 point, out float weight)
        {
            point = default;
            weight = 1f;
            OwlState state = _owl.State;
            if (state is OwlState.Leave or OwlState.Dead or OwlState.Feint or OwlState.PullUp) return false;

            PlayerComponentsContainer target = _owl.ResolveTarget();
            if (target != null)
            {
                point = EyeOf(target);
                return true;
            }

            weight = _idleLookWeight;
            float best = _idleLookRange * _idleLookRange;
            bool found = false;
            foreach (PlayerComponentsContainer player in _registry.Value.GetAll<PlayerComponentsContainer>())
            {
                if (player == null || !player.IsSpawned || player.Health == null || player.Health.IsDead) continue;
                float d = (player.Root.position - transform.position).sqrMagnitude;
                if (d >= best) continue;
                best = d;
                point = EyeOf(player);
                found = true;
            }
            return found;
        }

        private Vector3 EyeOf(PlayerComponentsContainer player)
        {
            if (player.IsOwner && player.CameraController != null) return player.CameraController.transform.position;
            return player.Root.position + Vector3.up * _victimEyeHeight;
        }
    }
}
