namespace Avgurenok.API
{
    /// <summary>
    /// IHoldInteractable with a second action on a short tap: E released within PlayerInteractor's tap window calls
    /// Tap() instead of canceling, a full hold calls Interact(). The progress ring appears only once the tap window
    /// has passed, so a tap never flashes it. HoldCanceled() is still called before Tap().
    /// </summary>
    public interface ITapOrHoldInteractable : IHoldInteractable
    {
        void Tap();
    }
}
