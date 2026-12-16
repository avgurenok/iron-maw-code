using Unity.Scripting.LifecycleManagement;
﻿using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// Snapshot of what InteractionPredictor currently sees as the winning candidate.
    /// Exactly one of Interactable/Draggable is non-null when IsEmpty is false.
    /// </summary>
    public readonly struct PredictedInteraction
    {
        public readonly IInteractable Interactable;
        public readonly IDraggable Draggable;

        // 🩶 Cast resolved once at construction — IsBlocked is polled every frame by the
        // predictor, and an `as` per frame per target is pure waste when the target is fixed.
        private readonly IBlockableInteractable _blockable;

        [NoAutoStaticsCleanup]
        public static readonly PredictedInteraction Empty = default;

        public PredictedInteraction(IInteractable interactable)
        {
            Interactable = interactable;
            Draggable = null;
            _blockable = interactable as IBlockableInteractable;
        }

        public PredictedInteraction(IDraggable draggable)
        {
            Interactable = null;
            Draggable = draggable;
            _blockable = draggable as IBlockableInteractable;
        }

        public bool IsEmpty => Interactable == null && Draggable == null;

        /// <summary>
        /// True when the target is aimable but the action would currently be refused.
        /// Live value — re-evaluated on every read, unlike the rest of this snapshot.
        /// </summary>
        public bool IsBlocked => _blockable != null && _blockable.IsActionBlocked;

        /// <summary>Identity check — used to detect "target changed" without allocating.</summary>
        public bool IsSameTarget(in PredictedInteraction other)
        {
            if (IsEmpty && other.IsEmpty) return true;
            return ReferenceEquals(Interactable, other.Interactable)
                && ReferenceEquals(Draggable, other.Draggable);
        }

        public Renderer[] GetOutlineRenderers()
        {
            if (Interactable != null) return Interactable.GetOutlineRenderers();
            if (Draggable != null) return Draggable.GetOutlineRenderers();
            return System.Array.Empty<Renderer>();
        }
    }
}