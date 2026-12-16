using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Owner-only exaggeration of the free arms on the first-person clone (FirstPersonBody): the walk/run clips swing the
    /// hands at the hips, out of a level view. Only the upper arm's forward/back swing angle (side view of the body,
    /// 0 = hanging straight down) is scaled by Gain and lifted forward; the clip's twist, elbow bend and wrists stay as
    /// they are, so the palms keep facing the body and the elbows never bend sideways. The extra is a function of the
    /// current pose only (no history), so idle/walk/run transitions stay as smooth as the clips' own blend.
    /// Applied after the Animator update (bones are rewritten every update, nothing accumulates). The networked body
    /// keeps the plain clips: other players never see this.
    /// </summary>
    public sealed class FirstPersonArmSwing
    {
        public float Gain = 1.3f;
        public float RunLiftDegrees = 15f;
        public float WalkLiftDegrees = 15f;
        /// <summary>0..1 while moving: hands and fingers hold the idle relation to the forearm (palm to the body, straight
        /// wrist) instead of the clips' wrist/finger flailing.</summary>
        public float HandHold = 1f;

        // Final swing limits (deg, side view): the fist never goes over the shoulder or deep behind the back.
        private const float MaxForwardDegrees = 55f;
        private const float MaxBackDegrees = 45f;
        private const float BlendSeconds = 0.25f;

        private readonly Transform _upperLeft, _upperRight, _lowerLeft, _lowerRight, _handLeft, _handRight;
        private readonly Transform[] _fingersLeft, _fingersRight;
        private readonly Quaternion[] _fingerRestLeft, _fingerRestRight;
        // Rest (idle) hand frame: forearm direction and medial (toward the body's midline) direction in hand-local axes.
        private Vector3 _restAlongLeft, _restMedialLeft, _restAlongRight, _restMedialRight;
        private bool _hasRest;
        private float _move, _run, _air, _fall, _airTime;

        // Airborne arm pose (deg): upper arm forward from hanging, out to its side (front view).
        public float JumpForwardDegrees = 70f;
        public float JumpOutwardDegrees = 30f;
        public float FallForwardDegrees = 80f;
        public float FallOutwardDegrees = 42f;
        private const float PaddleDegrees = 12f;
        private const float PaddleHz = 1.6f;
        private const float AirInSeconds = 0.12f;
        private const float AirOutSeconds = 0.25f;

        public float Move => _move;
        public float Air => _air;
        public float Fall => _fall;
        public float Run => _run;
        public bool HasRest => _hasRest;

        public FirstPersonArmSwing(Animator animator)
        {
            _upperLeft = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            _upperRight = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
            _lowerLeft = animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
            _lowerRight = animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
            _handLeft = animator.GetBoneTransform(HumanBodyBones.LeftHand);
            _handRight = animator.GetBoneTransform(HumanBodyBones.RightHand);
            _fingersLeft = Fingers(animator, HumanBodyBones.LeftThumbProximal, HumanBodyBones.LeftLittleDistal);
            _fingersRight = Fingers(animator, HumanBodyBones.RightThumbProximal, HumanBodyBones.RightLittleDistal);
            _fingerRestLeft = new Quaternion[_fingersLeft.Length];
            _fingerRestRight = new Quaternion[_fingersRight.Length];
        }

        public bool IsValid => _upperLeft != null && _upperRight != null && _lowerLeft != null && _lowerRight != null &&
                               _handLeft != null && _handRight != null;

        private static Transform[] Fingers(Animator animator, HumanBodyBones first, HumanBodyBones last)
        {
            var list = new System.Collections.Generic.List<Transform>();
            for (int b = (int)first; b <= (int)last; b++)
            {
                Transform t = animator.GetBoneTransform((HumanBodyBones)b);
                if (t != null) list.Add(t);
            }
            return list.ToArray();
        }

        /// <summary>Records the hands' and fingers' idle relation to the forearm. Call once on an idle pose.</summary>
        public void CaptureRest(Transform body)
        {
            if (!IsValid) return;
            CaptureHand(_lowerLeft, _handLeft, body.right, out _restAlongLeft, out _restMedialLeft);
            CaptureHand(_lowerRight, _handRight, -body.right, out _restAlongRight, out _restMedialRight);
            for (int i = 0; i < _fingersLeft.Length; i++) _fingerRestLeft[i] = _fingersLeft[i].localRotation;
            for (int i = 0; i < _fingersRight.Length; i++) _fingerRestRight[i] = _fingersRight[i].localRotation;
            _hasRest = true;
            _fingersSnappedLeft = _fingersSnappedRight = true;
        }

        private bool _fingersSnappedLeft, _fingersSnappedRight;

        /// <summary>
        /// A hand holding an item keeps ONE finger pose (the idle rest; before a rest exists, the first held frame): the
        /// walk/run clips flex the fingers every step, which reads as twitching on the grip. Call after the Animator update.
        /// </summary>
        public void PinFingers(bool left, float weight)
        {
            if (weight <= 0f) return;
            Transform[] fingers = left ? _fingersLeft : _fingersRight;
            Quaternion[] rest = left ? _fingerRestLeft : _fingerRestRight;
            ref bool snapped = ref left ? ref _fingersSnappedLeft : ref _fingersSnappedRight;
            if (!snapped)
            {
                for (int i = 0; i < fingers.Length; i++) rest[i] = fingers[i].localRotation;
                snapped = true;
            }
            for (int i = 0; i < fingers.Length; i++)
                fingers[i].localRotation = weight >= 1f ? rest[i] : Quaternion.Slerp(fingers[i].localRotation, rest[i], weight);
        }

        private static void CaptureHand(Transform lower, Transform hand, Vector3 medial, out Vector3 along, out Vector3 medialLocal)
        {
            Vector3 forearm = (hand.position - lower.position).normalized;
            along = hand.InverseTransformDirection(forearm);
            medialLocal = hand.InverseTransformDirection(Vector3.ProjectOnPlane(medial, forearm).normalized);
        }

        /// <summary>Drops the walk/run blend (the clone was hidden).</summary>
        public void Reset() => _move = _run = _air = _fall = _airTime = 0f;

        /// <param name="body">Player root (yaw only): its axes define the side view (the clone root carries the model axes).</param>
        /// <param name="horizontalSpeed">m/s over the ground.</param>
        /// <param name="leftFree">0..1: the left arm is not driven by IK (carry, station, dig, held action).</param>
        /// <param name="rightFree">0..1: same for the right arm (item in hand).</param>
        public void Apply(Transform body, float horizontalSpeed, bool running, bool airborne, float verticalSpeed, float leftFree,
            float rightFree, float dt)
        {
            if (!IsValid) return;
            float step = dt / BlendSeconds;
            float moveTarget = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.3f, 1.2f, horizontalSpeed));
            _move = Mathf.MoveTowards(_move, moveTarget, step);
            _run = Mathf.MoveTowards(_run, running ? moveTarget : 0f, step);

            // Airborne: quick in (the jump is short), slower out (the arms drop back after the landing).
            _air = Mathf.MoveTowards(_air, airborne ? 1f : 0f, dt / (airborne ? AirInSeconds : AirOutSeconds));
            _fall = Mathf.MoveTowards(_fall, airborne && verticalSpeed < -0.5f ? 1f : 0f, dt / AirInSeconds);
            _airTime = airborne ? _airTime + dt : 0f;
            if (_move <= 0f && _air <= 0f) return;

            float lift = Mathf.Lerp(WalkLiftDegrees * _move, RunLiftDegrees, _run);
            Swing(_upperLeft, _lowerLeft, leftFree * _move * (1f - _air), body, lift);
            Swing(_upperRight, _lowerRight, rightFree * _move * (1f - _air), body, lift);
            if (_air > 0f)
            {
                // Jump: arms thrown forward and in, hands at the lower screen edges; falling: higher and wider for balance,
                // with a slow paddle once the fall lasts.
                float forward = Mathf.Lerp(JumpForwardDegrees, FallForwardDegrees, _fall);
                float outward = Mathf.Lerp(JumpOutwardDegrees, FallOutwardDegrees, _fall);
                float paddle = _fall * Mathf.Clamp01((_airTime - 0.35f) / 0.3f) * PaddleDegrees;
                float phase = _airTime * PaddleHz * 2f * Mathf.PI;
                AirPose(_upperLeft, _lowerLeft, leftFree * _air, body, -1f, forward + paddle * Mathf.Sin(phase), outward);
                AirPose(_upperRight, _lowerRight, rightFree * _air, body, 1f, forward + paddle * Mathf.Sin(phase + Mathf.PI), outward);
            }
            float hold = Mathf.Max(_move, _air) * HandHold;
            if (!_hasRest || hold <= 0f) return;
            HoldHand(_lowerLeft, _handLeft, _restAlongLeft, _restMedialLeft, body.right, _fingersLeft, _fingerRestLeft, leftFree * hold);
            HoldHand(_lowerRight, _handRight, _restAlongRight, _restMedialRight, -body.right, _fingersRight, _fingerRestRight, rightFree * hold);
        }

        /// <summary>Turns the upper arm (shortest arc) to point forward by forwardDeg and out to its side by outwardDeg.</summary>
        private static void AirPose(Transform upper, Transform lower, float weight, Transform body, float side, float forwardDeg,
            float outwardDeg)
        {
            if (weight <= 0f) return;
            float f = forwardDeg * Mathf.Deg2Rad, o = outwardDeg * Mathf.Deg2Rad;
            Vector3 wanted = body.TransformDirection(new Vector3(side * Mathf.Sin(o), -Mathf.Cos(o) * Mathf.Cos(f), Mathf.Cos(o) * Mathf.Sin(f)));
            Vector3 arm = (lower.position - upper.position).normalized;
            Quaternion turn = Quaternion.FromToRotation(arm, wanted);
            upper.rotation = Quaternion.Slerp(Quaternion.identity, turn, weight) * upper.rotation;
        }

        private static void HoldHand(Transform lower, Transform hand, Vector3 restAlong, Vector3 restMedial, Vector3 medial,
            Transform[] fingers, Quaternion[] fingerRest, float weight)
        {
            if (weight <= 0f) return;
            Vector3 forearm = (hand.position - lower.position).normalized;
            Vector3 inward = Vector3.ProjectOnPlane(medial, forearm);
            if (inward.sqrMagnitude < 1e-4f) return; // forearm points sideways: no defined palm roll
            Quaternion target = Quaternion.LookRotation(forearm, inward.normalized) *
                                Quaternion.Inverse(Quaternion.LookRotation(restAlong, restMedial));
            hand.rotation = Quaternion.Slerp(hand.rotation, target, weight);
            for (int i = 0; i < fingers.Length; i++)
                fingers[i].localRotation = Quaternion.Slerp(fingers[i].localRotation, fingerRest[i], weight);
        }

        private void Swing(Transform upper, Transform lower, float weight, Transform body, float liftDegrees)
        {
            if (weight <= 0f) return;
            Vector3 arm = body.InverseTransformDirection(lower.position - upper.position);
            float angle = Mathf.Atan2(arm.z, -arm.y) * Mathf.Rad2Deg; // + = forward
            float target = Mathf.Clamp(angle * Gain + liftDegrees, -MaxBackDegrees, MaxForwardDegrees);
            float delta = (target - angle) * weight;
            // Turning about -right swings a hanging arm forward and up; the forearm and hand ride along unchanged.
            upper.rotation = Quaternion.AngleAxis(-delta, body.right) * upper.rotation;
        }
    }
}
