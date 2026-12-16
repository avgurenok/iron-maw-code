using UnityEngine;

namespace Avgurenok.API
{
    public static class MyMath
    {
        /// <summary>Framerate-independent exponential smoothing.</summary>
        /// <param name="remainFraction">Fraction of the distance remaining after 1 second (0.05 = 5%).</param>
        public static float ExpDecay(float current, float target, float remainFraction, float deltaTime)
        {
            return Mathf.Lerp(current, target, 1f - Mathf.Pow(remainFraction, deltaTime));
        }
    }
}
