namespace Avgurenok.API
{
    /// <summary>
    /// Anything the player can interact with by pressing E.
    ///
    /// InteractionPredictor finds all IInteractable/IDraggable candidates in range
    /// via a single SphereCast, then resolves the winner: IInteractable always
    /// beats IDraggable, ties within a category resolve by Priority then distance.
    ///
    /// ─── Priority convention ─────────────────────────────────────────────────────
    ///   10  LadderClimb       — grabs full player control, must win unambiguously
    ///    5  TrainDoor         — environmental, beats loose items
    ///    0  HeldItemBase      — default pickup
    ///  -10  (reserved)        — future low-priority interactables
    ///  min  TrainHorn, PaperPrinter — fallbacks, only when nothing else is in reach
    ///
    /// ─── CanInteract ─────────────────────────────────────────────────────────────
    /// PlayerInteractor checks CanInteract before selecting a candidate.
    /// Return false when the interactable is temporarily unavailable
    /// (e.g. door is already animating, ladder is blocked).
    /// </summary>
    public interface IInteractable : IHighlightable
    {
        int Priority { get; }
        bool CanInteract { get; }
        void Interact();
    }
}