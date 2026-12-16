namespace Avgurenok.API
{
    /// <summary>
    /// An interactable that the player holds and drags continuously.
    ///
    /// ─── Interaction model ────────────────────────────────────────────────────────
    /// InteractionPredictor discovers IDraggable via a shared SphereCast alongside
    /// IInteractable. DraggableController calls BeginDrag() on E-press only when the
    /// predictor's current target is this IDraggable, feeds DragTick() every
    /// LateUpdate while held, and calls EndDrag() on E-release or Cancel.
    ///
    /// ─── CanDrag vs IsHeldByMe ───────────────────────────────────────────────────
    /// CanDrag   — "can a new player grab this right now?" (false when occupied).
    ///             Checked once in TryBeginDrag before grabbing.
    ///
    /// IsHeldByMe — "is this object currently held by the local holder?"
    ///              True from BeginDrag until EndDrag on the holding client.
    ///              DraggableController checks this in LateUpdate to detect
    ///              unexpected loss of hold (e.g. server-side forced release).
    ///              Must NOT depend on network round-trip — purely local state. 🔑
    /// </summary>
    public interface IDraggable : IHighlightable
    {
        /// <summary>True when a new player can grab this object.</summary>
        bool CanDrag { get; }

        /// <summary>
        /// True from BeginDrag() until EndDrag() on the client that holds this object.
        /// Purely local — no NetworkVariable. Used by DraggableController to detect
        /// forced release without a CanDrag round-trip race condition.
        /// </summary>
        bool IsHeldByMe { get; }

        void BeginDrag();
        void DragTick(float rawDeltaY);
        void EndDrag();
    }
}