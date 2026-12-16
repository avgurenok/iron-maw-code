using System;
using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// Runs the single shared SphereCast per local player, resolves the winning
    /// IInteractable/IDraggable candidate, and exposes it for both action (E-press)
    /// and presentation (outline highlight) consumers. One instance per local player.
    /// </summary>
    public interface IInteractionPredictor : IRuntimable
    {
        PredictedInteraction Current { get; }

        /// <summary>
        /// True while the current target is aimable but its action would be refused
        /// (see IBlockableInteractable). Always false when there is no target.
        /// </summary>
        bool IsTargetBlocked { get; }

        /// <summary>Fires only when the winning candidate actually changes (not every frame).</summary>
        event Action<PredictedInteraction> OnTargetChanged;

        /// <summary>
        /// Fires only when the blocked state flips WITHIN the same target — e.g. the player's
        /// hands fill up while they keep staring at the same crate. A target change carries its
        /// own blocked state through OnTargetChanged + IsTargetBlocked, and does NOT fire this. ⚠️
        /// </summary>
        event Action<bool> OnTargetBlockedChanged;

        /// <summary>
        /// SphereCast and return the nearest component of type T, ignoring priority
        /// resolution entirely. For callers that need a concrete type rather than the
        /// resolved IInteractable/IDraggable winner (e.g. Adrenalin's teammate targeting,
        /// TrainKey's nearest-locked-door targeting).
        /// </summary>
        T FindNearest<T>() where T : Component;
    }
}