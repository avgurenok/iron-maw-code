using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Feeds a Forgotten.controller Animator from PlayerAnimNetState. Shared by the networked body (PlayerBodyAnimator,
    /// retro-stepped) and the local first-person clone (FirstPersonBody, per frame) so both read the state the same way.
    /// Each Animator keeps its own Jump/Throw counters (triggers are per Animator).
    /// </summary>
    public static class PlayerAnimatorParameters
    {
        private static readonly int VelXId = Animator.StringToHash("VelX");
        private static readonly int VelZId = Animator.StringToHash("VelZ");
        private static readonly int SpeedId = Animator.StringToHash("Speed");
        private static readonly int LocoSpeedId = Animator.StringToHash("LocoSpeed");
        private static readonly int ClimbSpeedId = Animator.StringToHash("ClimbSpeed");
        private static readonly int CrouchId = Animator.StringToHash("Crouch");
        private static readonly int GroundedId = Animator.StringToHash("Grounded");
        private static readonly int ClimbingId = Animator.StringToHash("Climbing");
        private static readonly int CarryId = Animator.StringToHash("Carry");
        private static readonly int JumpId = Animator.StringToHash("Jump");
        private static readonly int ThrowId = Animator.StringToHash("Throw");

        /// <summary>
        /// Sets every parameter and fires Jump/Throw when their counters changed since the previous call.
        /// The first counter values are a baseline (seen* = -1 initially), so late joiners don't replay old jumps.
        /// velocityDampSeconds > 0 eases VelX/VelZ/Speed/LocoSpeed toward the new values (Animator damping over deltaTime,
        /// the time the following Animator.Update advances): a step in velocity (idle -> walk -> run) would jump the blend
        /// tree to another pose in one update.
        /// </summary>
        public static void Push(Animator animator, in PlayerAnimNetState state, float maxLocoSpeedMultiplier, float locoCadence, float runCadence,
            float climbClipMetersPerSecond, ref int seenJumpCounter, ref int seenThrowCounter,
            float velocityDampSeconds = 0f, float deltaTime = 0f)
        {
            Vector3 velocity = state.LocalVelocity;
            Vector2 planar = new(velocity.x, velocity.z);
            float speed = planar.magnitude;
            bool crouch = state.MoveState == PlayerMoveState.Crouching;
            bool climbing = state.Has(PlayerAnimNetState.StateFlags.Climbing);

            float locoMultiplier = 1f;
            if (speed > 0.05f)
            {
                Vector2[] hull = crouch ? PlayerLocomotionClips.CrouchHull : PlayerLocomotionClips.StandHull;
                float reach = PlayerLocomotionClips.HullRadius(hull, planar / speed);
                if (speed > reach) locoMultiplier = Mathf.Min(speed / reach, maxLocoSpeedMultiplier);
                // Calmer steps than the clips (user call, feet slide more): eased in from idle so breathing keeps its pace.
                // Running: slower still, a heavier, longer-looking stride. The LocoSpeed damping smooths the state switch.
                float cadence = state.MoveState == PlayerMoveState.Running ? runCadence : locoCadence;
                locoMultiplier *= Mathf.Lerp(1f, cadence, Mathf.Clamp01(speed / PlayerLocomotionClips.WalkSpeed));
            }

            if (velocityDampSeconds > 0f && deltaTime > 0f)
            {
                animator.SetFloat(VelXId, planar.x, velocityDampSeconds, deltaTime);
                animator.SetFloat(VelZId, planar.y, velocityDampSeconds, deltaTime);
                animator.SetFloat(SpeedId, speed, velocityDampSeconds, deltaTime);
                animator.SetFloat(LocoSpeedId, locoMultiplier, velocityDampSeconds, deltaTime);
            }
            else
            {
                animator.SetFloat(VelXId, planar.x);
                animator.SetFloat(VelZId, planar.y);
                animator.SetFloat(SpeedId, speed);
                animator.SetFloat(LocoSpeedId, locoMultiplier);
            }
            animator.SetFloat(ClimbSpeedId, climbing ? Mathf.Abs(velocity.y) / climbClipMetersPerSecond : 0f);
            animator.SetBool(CrouchId, crouch);
            animator.SetBool(GroundedId, state.Has(PlayerAnimNetState.StateFlags.Grounded));
            animator.SetBool(ClimbingId, climbing);
            animator.SetBool(CarryId, state.Has(PlayerAnimNetState.StateFlags.Carrying));

            if (seenJumpCounter >= 0 && state.JumpCounter != seenJumpCounter) animator.SetTrigger(JumpId);
            if (seenThrowCounter >= 0 && state.ThrowCounter != seenThrowCounter) animator.SetTrigger(ThrowId);
            seenJumpCounter = state.JumpCounter;
            seenThrowCounter = state.ThrowCounter;
        }

        /// <summary>An unconsumed trigger (jump while on a ladder) must not fire a second later: call after the Animator update.</summary>
        public static void ResetTriggers(Animator animator)
        {
            animator.ResetTrigger(JumpId);
            animator.ResetTrigger(ThrowId);
        }
    }
}
