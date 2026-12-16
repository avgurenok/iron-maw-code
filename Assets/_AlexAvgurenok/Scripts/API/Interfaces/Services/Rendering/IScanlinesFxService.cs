namespace Avgurenok.API
{
    /// <summary>
    /// Optional runtime override for scanline intensity (e.g. pulse on hover, corrupt-glitch spike).
    /// If unregistered, ScanlinesCustomPass falls back to its own inspector value.
    /// </summary>
    public interface IScanlinesFxService : IService
    {
        float CurrentIntensity { get; }
    }
}