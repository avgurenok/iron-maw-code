using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// "Can a standing body be put here?": a free capsule and floor under the feet. Shared by the device operator
    /// (turning around the column) and the harpoon (where a reeled-in catch lands). Up to two roots are ignored
    /// (the body itself, the device).
    /// </summary>
    public static class BodySpace
    {
        [NoAutoStaticsCleanup] private static readonly Collider[] Overlaps = new Collider[16];
        [NoAutoStaticsCleanup] private static readonly RaycastHit[] FloorHits = new RaycastHit[8];

        /// <param name="stepHeight">Obstacles below this height over the feet don't count (hatches, rails, steps).</param>
        public static bool CanStandAt(Vector3 root, float radius, float height, float floorDepth,
            int blockingLayers, int floorLayers, Transform ignoreA, Transform ignoreB, float stepHeight = 0.08f)
        {
            Vector3 up = Vector3.up;
            Vector3 bottom = root + up * (radius + stepHeight);
            Vector3 top = root + up * (height - radius);

            int count = Physics.OverlapCapsuleNonAlloc(bottom, top, radius, Overlaps, blockingLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
                if (!IsIgnored(Overlaps[i].transform, ignoreA, ignoreB)) return false;

            int hits = Physics.RaycastNonAlloc(root + up * 0.4f, Vector3.down, FloorHits, 0.4f + floorDepth, floorLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hits; i++)
                if (!IsIgnored(FloorHits[i].collider.transform, ignoreA, ignoreB)) return true;
            return false;
        }

        /// <summary>
        /// "Can a lying body (a carcass) be put here?": a free low box of <paramref name="radius"/> around the spot and
        /// floor under its center and all around its rim, so a body that sprawls on landing doesn't hang over an edge.
        /// </summary>
        public static bool CanLieAt(Vector3 root, float radius, float height, float floorDepth,
            int blockingLayers, int floorLayers, Transform ignoreA, Transform ignoreB)
        {
            const float clearance = 0.08f;
            Vector3 halfExtents = new(radius, height * 0.5f, radius);
            int count = Physics.OverlapBoxNonAlloc(root + Vector3.up * (clearance + height * 0.5f), halfExtents, Overlaps,
                Quaternion.identity, blockingLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
                if (!IsIgnored(Overlaps[i].transform, ignoreA, ignoreB)) return false;

            if (!HasFloor(root, floorDepth, floorLayers, ignoreA, ignoreB)) return false;
            for (int k = 0; k < RimPoints; k++)
            {
                float angle = k * (360f / RimPoints) * Mathf.Deg2Rad;
                Vector3 rim = root + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * radius;
                if (!HasFloor(rim, floorDepth, floorLayers, ignoreA, ignoreB)) return false;
            }
            return true;
        }

        private const int RimPoints = 8;

        private static bool HasFloor(Vector3 at, float floorDepth, int floorLayers, Transform ignoreA, Transform ignoreB)
        {
            int hits = Physics.RaycastNonAlloc(at + Vector3.up * 0.4f, Vector3.down, FloorHits, 0.4f + floorDepth, floorLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hits; i++)
                if (!IsIgnored(FloorHits[i].collider.transform, ignoreA, ignoreB)) return true;
            return false;
        }

        private static bool IsIgnored(Transform t, Transform a, Transform b) =>
            (a != null && t.IsChildOf(a)) || (b != null && t.IsChildOf(b));
    }
}
