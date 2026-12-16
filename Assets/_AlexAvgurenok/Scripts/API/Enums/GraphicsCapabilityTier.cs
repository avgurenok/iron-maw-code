namespace Avgurenok.API
{
    /// <summary>
    /// Hardware class, detected once at startup from actual GPU capabilities rather than the card name.
    /// Drives silent fallbacks: the pipeline does not check hardware support itself, so "enabled in the asset"
    /// does not mean "works on this card" (e.g. HDRP on Kepler logged a volumetrics error every frame).
    /// </summary>
    public enum GraphicsCapabilityTier
    {
        /// <summary>Everything on: the card supports what the project targets.</summary>
        Full = 0,

        /// <summary>Works, but with tight memory/API headroom. Heavy options are reduced.</summary>
        Reduced = 1,

        /// <summary>Some features are unavailable. Decorative effects are turned off.</summary>
        Minimal = 2,
    }
}
