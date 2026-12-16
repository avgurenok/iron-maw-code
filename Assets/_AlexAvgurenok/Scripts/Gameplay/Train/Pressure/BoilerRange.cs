using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// How far the boiler carries the train, from the game's own formulas: drain per second is constant at a lever
    /// position, speed is linear in pressure up to the nominal pressure (TrainAuthority.BoilerSpeed). So above nominal a
    /// meter costs drain / speed; below it the train slows as the gauge falls and p² = p0² - 2·drain·nominal/speed · x.
    /// Pure and stateless: the dead-end crate (server) and the Fuel Catalog (editor) both use it.
    /// </summary>
    public static class BoilerRange
    {
        /// <summary>Meters the train rolls on <paramref name="pressure"/> until the boiler is dead (no feed, one lever position).</summary>
        public static float Meters(float pressure, float drainPerSecond, float speedAtNominal, float nominalPressure)
        {
            if (pressure <= 0f) return 0f;
            if (drainPerSecond <= 0f) return float.PositiveInfinity;
            if (speedAtNominal <= 0f) return 0f;

            float nominal = Mathf.Max(0.01f, nominalPressure);
            float above = Mathf.Max(0f, pressure - nominal) * speedAtNominal / drainPerSecond;
            float low = Mathf.Min(pressure, nominal);
            return above + low * low / LowCoefficient(drainPerSecond, speedAtNominal, nominal);
        }

        /// <summary>Pressure that carries the train exactly <paramref name="meters"/> from a standstill fire to a dead one.</summary>
        public static float PressureFor(float meters, float drainPerSecond, float speedAtNominal, float nominalPressure)
        {
            if (meters <= 0f || drainPerSecond <= 0f) return 0f;
            if (speedAtNominal <= 0f) return float.PositiveInfinity;

            float nominal = Mathf.Max(0.01f, nominalPressure);
            float k = LowCoefficient(drainPerSecond, speedAtNominal, nominal);
            float lowMeters = nominal * nominal / k;
            if (meters <= lowMeters) return Mathf.Sqrt(k * meters);
            return nominal + (meters - lowMeters) * drainPerSecond / speedAtNominal;
        }

        // Below nominal: dp/dx = -drain·nominal / (speed·p)  =>  p² = p0² - k·x.
        private static float LowCoefficient(float drain, float speed, float nominal) => 2f * drain * nominal / speed;
    }
}
