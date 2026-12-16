namespace Avgurenok.API
{
    /// <summary>
    /// Optional companion to IInteractable: E must be held for HoldSeconds before Interact() fires.
    /// PlayerInteractor drives the hold for the local player and shows the radial progress
    /// (InteractionHoldIndicator). HoldSeconds &lt;= 0 means a plain tap.
    /// Releasing E, losing the target or CanInteract going false cancels the hold.
    /// </summary>
    public interface IHoldInteractable
    {
        /// <summary>Seconds to hold right now. Polled when E goes down.</summary>
        float HoldSeconds { get; }

        /// <summary>E went down on this target with HoldSeconds &gt; 0.</summary>
        void HoldStarted();

        /// <summary>Hold aborted before completion. Not called after Interact().</summary>
        void HoldCanceled();
    }
}
