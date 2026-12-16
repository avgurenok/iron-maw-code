using System;

namespace Avgurenok.API
{
    /// <summary>
    /// Abstract CRT "corruption level" (0..1) for GlitchScreenPass. Base is the steady background (e.g. Void dread tiers),
    /// Spike a temporary burst (glitch/screamer/anomaly peak); the result is clamped in the pass.
    /// Mirrors the IDitherFxService contract so both passes are driven the same way.
    /// </summary>
    public interface IGlitchFxService : IRuntimable
    {
        float CurrentIntensity { get; }

        void SetBaseIntensity(float intensity01);

        /// <summary>One-shot pulse with fade-out. Overwrites an unfinished pulse instead of adding to it.</summary>
        void TriggerSpike(float intensity01, float holdSeconds, float fadeOutSeconds = 0.5f);

        /// <summary>Continuous override held by the caller (e.g. distance to the monster). 0 clears it.</summary>
        void SetContinuousSpike(float intensity01);

        void ResetForNewSession();
    }
}