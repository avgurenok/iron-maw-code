using System;
using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// Implemented by a HeldItemBase subclass whose OnUse() effect resolves a target
    /// ahead of time — e.g. Adrenalin picks the nearest teammate to inject. Lets a
    /// highlight system show the exact same target the item would act on if used
    /// right now, without OutlineCustomPass/InteractionPredictor knowing anything
    /// about item-specific targeting logic. 🎯
    ///
    /// This is a SEPARATE highlight channel from IInteractable/IDraggable — a held
    /// item's use-target is not "what E would interact with", it's "who Use would
    /// affect". Both can be lit up on screen at once (e.g. a door outlined by E-target
    /// plus a teammate outlined by the syringe in hand) — that overlap is intentional,
    /// not a conflict to resolve.
    /// </summary>
    public interface IUseTargetPredictor : IRuntimable
    {
        /// <summary>
        /// True only when this item could actually resolve and act on a real target
        /// right now (in-hand, uses remaining, not mid-animation, etc). False means
        /// "don't call GetCurrentTargetRenderers — there is nothing to predict".
        /// </summary>
        bool CanPredictTarget { get; }

        /// <summary>Renderers to outline for the currently resolved target, or empty if none.</summary>
        Renderer[] GetCurrentTargetRenderers();

        /// <summary>Fires whenever the resolved target changes, including changing to "none".</summary>
        event Action OnPredictedTargetChanged;
    }
}