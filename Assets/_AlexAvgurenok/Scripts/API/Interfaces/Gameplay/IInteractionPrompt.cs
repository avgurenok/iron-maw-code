namespace Avgurenok.API
{
    /// <summary>
    /// Optional companion to IInteractable: a controls line shown near the bottom of the screen while the player aims
    /// at it ("E  OPERATE     HOLD E  DISMANTLE"). Polled every frame for the current target only; keep it cheap.
    /// Null or empty shows nothing.
    /// </summary>
    public interface IInteractionPrompt
    {
        string InteractionPrompt { get; }
    }
}
