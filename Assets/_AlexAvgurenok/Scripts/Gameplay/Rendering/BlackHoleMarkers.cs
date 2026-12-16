using Unity.Scripting.LifecycleManagement;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Black holes that must stay visible at any distance. The pyramid mesh is CPU-culled once it is past the
    /// camera's far plane, so BlackHoleDistortionFeature draws a tiny screen-space black marker for each
    /// registered renderer instead (depth-tested against the scene, so occluders still hide it).
    /// Centre and radius come from the renderer's local bounds and root bone, not Renderer.bounds,
    /// which is not reliable while the renderer is culled.
    /// </summary>
    public static class BlackHoleMarkers
    {
        [NoAutoStaticsCleanup]
        private static readonly List<SkinnedMeshRenderer> Renderers = new();

        public static void Register(SkinnedMeshRenderer renderer)
        {
            if (renderer != null && !Renderers.Contains(renderer)) Renderers.Add(renderer);
        }

        public static void Unregister(SkinnedMeshRenderer renderer)
        {
            if (renderer != null) renderer.forceRenderingOff = false;
            Renderers.Remove(renderer);
        }

        /// <summary>
        /// Fills <paramref name="results"/> with (centre xyz, radius) of every live black hole that is not walled off.
        /// Past the draw radius, walls are no longer rendered (so the depth buffer cannot hide the hole behind
        /// them), so a physics ray from the camera to the hole stands in for the depth test there. Far-tier station
        /// facades do render past it, but their endless full-height shell barrier blocks the ray as well: both agree.
        /// </summary>
        public static void Collect(List<Vector4> results, Camera camera)
        {
            results.Clear();
            for (int i = Renderers.Count - 1; i >= 0; i--)
            {
                SkinnedMeshRenderer smr = Renderers[i];
                if (smr == null) { Renderers.RemoveAt(i); continue; }
                if (!smr.enabled || !smr.gameObject.activeInHierarchy) continue;

                Measure(smr, out Vector3 centre, out float radius);
                if (SphericalFarClip.TryGetRadius(camera, out float drawRadius))
                {
                    bool walled = IsWalledOff(camera, centre, radius, drawRadius);
                    // Past the draw radius the walls are not rendered, so the mesh would show through them too.
                    smr.forceRenderingOff = walled;
                    if (walled) continue;
                }
                results.Add(new Vector4(centre.x, centre.y, centre.z, radius));
            }
        }

        /// <summary>Centre and bounding-sphere radius of the first live black hole (gameplay look-at target).</summary>
        public static bool TryGetFirst(out Vector3 centre, out float radius)
        {
            foreach (SkinnedMeshRenderer smr in Renderers)
            {
                if (smr == null || !smr.enabled || !smr.gameObject.activeInHierarchy) continue;
                Measure(smr, out centre, out radius);
                return true;
            }
            centre = default;
            radius = 0f;
            return false;
        }

        private static void Measure(SkinnedMeshRenderer smr, out Vector3 centre, out float radius)
        {
            Transform root = smr.rootBone != null ? smr.rootBone : smr.transform;
            Bounds local = smr.localBounds;
            centre = root.TransformPoint(local.center);
            Vector3 scale = root.lossyScale;
            radius = local.extents.magnitude * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
        }

        // Probe directions in camera space (x right, y up), in units of the hole radius.
        private static readonly Vector2[] WallProbes =
        {
            new(0f, 0f), new(0f, 0.6f), new(0f, -0.6f), new(0.5f, -0.5f), new(-0.5f, -0.5f),
        };

        /// <summary>Public twin of the culling test, for gameplay checks (sighting scene).</summary>
        public static bool IsVisibleMesh(SkinnedMeshRenderer smr) => smr != null && smr.enabled && !smr.forceRenderingOff && smr.isVisible;

        /// <summary>First registered pyramid renderer, if any.</summary>
        public static SkinnedMeshRenderer First()
        {
            foreach (SkinnedMeshRenderer smr in Renderers)
                if (smr != null && smr.enabled && smr.gameObject.activeInHierarchy) return smr;
            return null;
        }

        /// <summary>
        /// Walled off only when every probe ray is blocked, and only by geometry PAST the draw radius: anything nearer is
        /// rendered and hides the pyramid honestly through depth (a tree in front just draws over it, no pop).
        /// </summary>
        private static bool IsWalledOff(Camera camera, Vector3 centre, float radius, float drawRadius)
        {
            Transform eye = camera.transform;
            Vector3 origin = eye.position;
            if ((centre - origin).magnitude <= drawRadius) return false;

            foreach (Vector2 probe in WallProbes)
            {
                Vector3 point = centre + eye.right * (probe.x * radius) + eye.up * (probe.y * radius);
                Vector3 delta = point - origin;
                float distance = delta.magnitude;
                Vector3 dir = delta / distance;
                // Start at the draw radius; stop a radius short so the monster's own colliders never count as a wall.
                float length = distance - radius - drawRadius;
                if (length <= 0f) return false;
                if (!Physics.Raycast(origin + dir * drawRadius, dir, length, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    return false;
            }
            return true;
        }
    }
}
