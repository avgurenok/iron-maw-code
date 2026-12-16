namespace Avgurenok.API
{
    /// <summary>
    /// Optional companion to IInteractable: "you can aim at me, but pressing E right now
    /// would do nothing — and here is that fact one frame BEFORE you press it".
    ///
    /// Deliberately NOT folded into CanInteract: CanInteract == false drops the candidate out
    /// of InteractionPredictor's race entirely, so it gets no outline at all. That's correct
    /// for a door mid-animation, and wrong for a pickup the player simply has no free hand
    /// for — that one must stay highlighted, just greyed out, or the item reads as broken. 🩶
    ///
    /// Polled every frame by InteractionPredictor, for the current target only.
    /// Keep the getter cheap and allocation-free.
    /// </summary>
    public interface IBlockableInteractable
    {
        bool IsActionBlocked { get; }
    }
}