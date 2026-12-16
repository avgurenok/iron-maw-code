namespace Avgurenok.Gameplay
{
    /// <summary>
    /// One independent contributor to the LOCAL player's global HDRP post state. Sibling of
    /// ICameraEffectSource: that interface owns camera transform distortion, this one owns
    /// GlobalGameRenderingVolume parameters that more than one system now wants to touch.
    ///
    /// Nobody writes the global Volume directly anymore — GlobalVolumeCompositor is the single
    /// writer. Combination rule differs per channel and is documented on each property, because
    /// "adrenalin brightens" and "distance darkens" must survive happening at the same time.
    /// </summary>
    public interface IGlobalVolumeEffectSource
    {
        /// <summary>EV added to Exposure.compensation. SUMMED — adrenalin pushes up, warmth loss pulls down.</summary>
        float ExposureEvDelta { get; }

        /// <summary>
        /// Added to LensDistortion.intensity (HDRP -1..1). SUMMED, then clamped by the compositor.
        /// Signed on purpose: a NEGATIVE delta bulges the frame outward, and MAX-combining would
        /// silently swallow exactly that direction (Max(-0.3, 0) == 0), so this channel sums.
        /// </summary>
        float LensDistortionDelta { get; }

        /// <summary>WhiteBalance.temperature delta, HDRP -100..100 scale. SUMMED.</summary>
        float TemperatureDelta { get; }

        /// <summary>WhiteBalance.tint delta, HDRP -100..100 scale. SUMMED.</summary>
        float TintDelta { get; }

        /// <summary>ColorAdjustments.saturation delta, HDRP -100..100 scale. SUMMED.</summary>
        float SaturationDelta { get; }

        /// <summary>
        /// ColorAdjustments.contrast delta, HDRP -100..100 scale. SUMMED.
        /// Deliberately a separate channel from saturation: contrast pivots around mid-grey, so
        /// lowering it makes the image MILKY without making it darker — the look of light with no
        /// fire in it. Saturation kills what colour something is; this kills whether it has form.
        /// </summary>
        float ContrastDelta { get; }

        /// <summary>Multiplier for Fog.meanFreePath. MULTIPLIED across sources — 1 means untouched.</summary>
        float FogAttenuationMultiplier { get; }

        /// <summary>
        /// Requested ABSOLUTE Vignette.intensity 0..1. MAX-combined with the other sources and the profile
        /// base: a source can only darken the frame further, never lower or reset another claimant's vignette.
        /// </summary>
        float VignetteIntensity => 0f;

        /// <summary>Vignette color, used only while this source's intensity is the winning one.</summary>
        UnityEngine.Color VignetteColor => UnityEngine.Color.black;

        /// <summary>
        /// True = an ambient tint of the frame (a leg condition's cold look), not a competing claim. Ambient sources
        /// never hide a threat vignette (heartbeat): the compositor layers the threat's color over them.
        /// </summary>
        bool VignetteIsAmbient => false;

        /// <summary>Ambient sources only: 0 = the profile's own vignette, 1 = this source's fully (eases in and out).</summary>
        float VignetteAmbientBlend => 1f;
    }
}