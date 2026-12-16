using Avgurenok.API;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Dormant items far from every player have their colliders off, so physics can't see them. Line throwers
    /// (harpoon launcher, grapple hook) find them through WorldItemActivationDirector and HarpoonAimBounds instead.
    /// </summary>
    public static class HarpoonDormantItems
    {
        /// <summary>
        /// The nearest dormant item whose bounds come within <paramref name="radius"/> of the segment, closer along it
        /// than <paramref name="bestDistance"/> and accepted by <paramref name="accept"/>. Live items are left to physics.
        /// </summary>
        public static bool TryFindNearSegment(WorldItemActivationDirector director, List<IProximityActivated> scratch,
            Vector3 from, Vector3 direction, float distance, float radius, System.Func<HeldItemBase, bool> accept,
            ref float bestDistance, out HeldItemBase best, out Bounds bestBounds)
        {
            best = null;
            bestBounds = default;
            if (director == null) return false;

            Vector3 to = from + direction * distance;
            scratch.Clear();
            // Item roots may sit off their mesh center: a couple of meters of slack for the cell lookup.
            director.CollectNearSegment(from, to, radius + 2f, scratch);
            for (int i = 0; i < scratch.Count; i++)
            {
                if (scratch[i] is not HeldItemBase item || item == null || !item.IsDormant) continue;
                if (!((IHarpoonTarget)item).CanBeDragged || (accept != null && !accept(item))) continue;

                Bounds bounds = item.HarpoonAimBounds;
                float along = Mathf.Clamp(Vector3.Dot(bounds.center - from, direction), 0f, distance);
                Vector3 onLine = from + direction * along;
                if (bounds.SqrDistance(onLine) > radius * radius) continue;
                if (along >= bestDistance) continue;
                best = item;
                bestBounds = bounds;
                bestDistance = along;
            }
            scratch.Clear();
            return best != null;
        }
    }
}
