using System;

namespace Avgurenok.API
{
    /// <summary>
    /// Abstract image "corruption level" (0..1) for DitherCustomPass. Base is the steady background, Spike a temporary
    /// burst (glitch/anomaly/nearby monster). Result = base + spike, clamped in the pass. Purely local visual effect.
    /// </summary>
    public interface IDitherFxService : IService, IRuntimable
    {
        float CurrentIntensity { get; }

        void SetBaseIntensity(float intensity01);

        /// <summary>One-shot pulse with fade-out: glitch, screamer, anomaly peak.</summary>
        void TriggerSpike(float intensity01, float holdSeconds, float fadeOutSeconds = 0.5f);

        /// <summary>Continuous override held by the caller (e.g. distance to the monster). 0 clears it.</summary>
        void SetContinuousSpike(float intensity01);

        void ResetForNewSession();
    }
}