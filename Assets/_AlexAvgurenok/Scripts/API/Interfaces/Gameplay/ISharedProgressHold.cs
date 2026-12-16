namespace Avgurenok.API
{
    /// <summary>
    /// IHoldInteractable whose work is shared and server-owned (several players clearing one thing). While E is held the
    /// ring shows <see cref="SharedProgress01"/> instead of the local hold time, and the hold never completes locally:
    /// the target ends it by going CanInteract = false. HoldStarted / HoldCanceled bracket the local player's part.
    /// </summary>
    public interface ISharedProgressHold : IHoldInteractable
    {
        /// <summary>Replicated progress 0..1 of the whole job.</summary>
        float SharedProgress01 { get; }
    }
}
