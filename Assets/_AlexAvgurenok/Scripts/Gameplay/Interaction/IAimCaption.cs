namespace Avgurenok.Gameplay
{
    /// <summary>
    /// An interactable that explains itself in the under-crosshair caption line (RemnantPriceCaption) while aimed at:
    /// shop goods say what they do and what they cost. Lines are split on '\n'; null or empty shows nothing.
    /// </summary>
    public interface IAimCaption
    {
        string AimCaption { get; }
    }
}
