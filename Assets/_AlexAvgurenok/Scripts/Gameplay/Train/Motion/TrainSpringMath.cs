using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Framerate-independent exponential smoothing factor for spring-like follow behavior.
    /// Usage: current = Lerp/Slerp(current, target, ExpSmoothFactor(rate, dt)).
    /// Overshoot-free, unlike SmoothDamp under some max-speed configs.
    /// </summary>
    public static class TrainSpringMath
    {
        public static float ExpSmoothFactor(float rate, float deltaTime)
        {
            return 1f - Mathf.Exp(-rate * deltaTime);
        }

        /// <summary>
        /// Projects the target forward by the steady-state exponential lag (speed / rate) so smoothing
        /// toward it cancels the lag at constant speed. Pure function: the caller updates previousTarget.
        /// </summary>
        public static Vector3 PredictLagCompensatedTarget(
            Vector3 targetPosition, Vector3 previousTargetPosition, float rate, float deltaTime)
        {
            if (deltaTime <= 0f) return targetPosition;

            Vector3 observedVelocity = (targetPosition - previousTargetPosition) / deltaTime;
            float predictedLagSeconds = 1f / rate;
            return targetPosition + observedVelocity * predictedLagSeconds;
        }
    }
}