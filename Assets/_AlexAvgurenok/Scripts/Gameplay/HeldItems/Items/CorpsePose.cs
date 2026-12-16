using Unity.Scripting.LifecycleManagement;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Copies a living body's pose onto the corpse bones of the same FBX (bones match by name).
    /// The anchor (pelvis) is placed by WORLD pose relative to the root, since living and dead models may sit
    /// differently in their prefabs; below the anchor hierarchies match, so each bone copies local pose as is.
    /// </summary>
    public static partial class CorpsePose
    {
        [AutoStaticsCleanup]
        private static readonly Dictionary<string, Transform> ByName = new();

        /// <param name="sourceSkeleton">Skeleton root of the living body (usually its Animator).</param>
        /// <param name="sourceRoot">World root of the living body (feet position, heading).</param>
        /// <param name="anchor">Corpse anchor bone (pelvis).</param>
        /// <returns>False if the living body has no bone named like the anchor.</returns>
        public static bool CopyBones(Transform sourceSkeleton, Transform sourceRoot, Transform anchor, Transform corpseRoot)
        {
            ByName.Clear();
            foreach (Transform t in sourceSkeleton.GetComponentsInChildren<Transform>(true))
                ByName.TryAdd(t.name, t);

            if (!ByName.TryGetValue(anchor.name, out Transform sourceAnchor))
            {
                ByName.Clear();
                return false;
            }

            Quaternion rootDelta = corpseRoot.rotation * Quaternion.Inverse(sourceRoot.rotation);
            anchor.SetPositionAndRotation(
                corpseRoot.position + rootDelta * (sourceAnchor.position - sourceRoot.position),
                rootDelta * sourceAnchor.rotation);

            foreach (Transform t in anchor.GetComponentsInChildren<Transform>(true))
            {
                if (t == anchor || !ByName.TryGetValue(t.name, out Transform from)) continue;
                t.SetLocalPositionAndRotation(from.localPosition, from.localRotation);
            }

            ByName.Clear();
            return true;
        }
    }
}
