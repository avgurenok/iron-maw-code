using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Real locomotion clip speeds (m/s), measured from the Synty RootMotion versions. Shared by the Animator
    /// Controller builder (blend tree positions) and PlayerBodyAnimator (playback speed so feet don't slide).
    /// If the clips change, remeasure here and rebuild the controller.
    /// </summary>
    public static class PlayerLocomotionClips
    {
        public const float WalkSpeed = 1.46f;
        public const float JogSpeed = 2.60f;
        public const float SprintSpeed = 7.27f; // forward only
        public const float CrouchSpeed = 1.46f;

        private const float Diagonal = 0.70710678f;

        /// <summary>
        /// Outer hull of the standing blend tree, clockwise from forward. Sprint is forward-only, so fast strafing
        /// is capped by the jog ring.
        /// </summary>
        public static readonly Vector2[] StandHull =
        {
            new(0f, SprintSpeed),
            new(JogSpeed * Diagonal, JogSpeed * Diagonal),
            new(JogSpeed, 0f),
            new(JogSpeed * Diagonal, -JogSpeed * Diagonal),
            new(0f, -JogSpeed),
            new(-JogSpeed * Diagonal, -JogSpeed * Diagonal),
            new(-JogSpeed, 0f),
            new(-JogSpeed * Diagonal, JogSpeed * Diagonal),
        };

        public static readonly Vector2[] CrouchHull =
        {
            new(0f, CrouchSpeed),
            new(CrouchSpeed * Diagonal, CrouchSpeed * Diagonal),
            new(CrouchSpeed, 0f),
            new(CrouchSpeed * Diagonal, -CrouchSpeed * Diagonal),
            new(0f, -CrouchSpeed),
            new(-CrouchSpeed * Diagonal, -CrouchSpeed * Diagonal),
            new(-CrouchSpeed, 0f),
            new(-CrouchSpeed * Diagonal, CrouchSpeed * Diagonal),
        };

        /// <summary>
        /// Distance from the center to the hull along the unit <paramref name="direction"/>. Player speed beyond it
        /// isn't covered by the blend tree, so the remainder goes into playback speed.
        /// </summary>
        public static float HullRadius(Vector2[] hull, Vector2 direction)
        {
            float best = float.MaxValue;
            for (int i = 0; i < hull.Length; i++)
            {
                Vector2 a = hull[i];
                Vector2 edge = hull[(i + 1) % hull.Length] - a;

                float denom = Cross(direction, edge);
                if (Mathf.Abs(denom) < 1e-6f) continue;

                float t = Cross(a, edge) / denom;      // along the ray
                float s = Cross(a, direction) / denom; // along the edge
                if (t > 0f && s >= 0f && s <= 1f && t < best) best = t;
            }

            return best == float.MaxValue ? 1f : best;
        }

        private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
    }
}
