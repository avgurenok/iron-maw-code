namespace Avgurenok.API
{
    /// <summary>
    /// Implemented by anything that drives a physical Light's on/off and intensity over time
    /// (steady burn, flicker, power-down fade, dead/revive envelope) and wants a paired
    /// emissive glass/bulb mesh to mirror that brightness — see VoidLightMaterialSync, the
    /// one class actually consuming this. One interface instead of duplicating the mirror
    /// logic inside every light-owning item (GasLamp, Flashlight, the train headlight, ...).
    /// </summary>
    public interface IEmissiveLightSource
    {
        /// <summary>0 = fully off, 1 = full/idle brightness. Whatever fraction of its own
        /// baseline this source actually applied to its Light THIS frame.</summary>
        float CurrentBrightnessFactor { get; }
    }
}
