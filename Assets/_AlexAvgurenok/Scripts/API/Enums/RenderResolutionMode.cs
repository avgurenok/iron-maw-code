namespace Avgurenok.API
{
    public enum RenderResolutionMode
    {
        Native = 0,      // No RT, render at screen resolution
        FixedHeight = 1, // Hor+: fixed height, width follows monitor aspect (default)
        FixedExact = 2   // Exactly W x H, the rest is letterboxed
    }
}