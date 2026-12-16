using Unity.Scripting.LifecycleManagement;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Surface under a character footprint, read the way physics supports the capsule:
    ///   - a sphere the size of the capsule bottom swept down finds what actually holds the character (a thin grate
    ///     bar the rays can all miss);
    ///   - rays from the center and a ring vote on flat seams (wood/metal frame, plinth/snow).
    /// Only samples at the supporting height (the highest contact, minus a tolerance) vote, so grate gaps, drain slots
    /// and pits under the feet are ignored. Per sample: GroundSurfaceTag first, then the material binding; unbound
    /// samples don't vote. Ties: center ray, then the sphere contact.
    /// False when nothing bound is under the footprint (callers fall back to rails, then Concrete if supported or Snow in mid-air).
    /// </summary>
    public static class GroundSurfaceProbe
    {
        private const float ProbeUp = 0.3f;
        private const float ProbeDown = 1.2f;
        private const float MaxAboveFeet = 0.15f;     // higher hits are a wall or curb beside the foot, not under it
        private const float SupportTolerance = 0.08f;
        private const float SphereScale = 0.95f;      // a hair thinner than the capsule, so walls it leans on are not swept
        private const float RingScale = 0.9f;
        private const int RingRays = 8;
        private const int Unknown = -1;

        private static readonly RaycastHit[] Hits = new RaycastHit[8];
        [NoAutoStaticsCleanup]
        private static readonly List<Material> Materials = new();
        private static readonly float[] SampleHeight = new float[RingRays + 2];
        private static readonly int[] SampleSurface = new int[RingRays + 2];
        private static readonly int[] Votes = new int[8];

        /// <param name="radius">CharacterController radius.</param>
        public static bool TryProbe(Vector3 feet, float radius, GroundSurfaceMaterialsSO bindings, out GroundSurface surface)
            => TryProbe(feet, radius, bindings, out surface, out _);

        /// <param name="supported">Something solid is under the footprint, bound or not (false = mid-air).</param>
        public static bool TryProbe(Vector3 feet, float radius, GroundSurfaceMaterialsSO bindings, out GroundSurface surface,
            out bool supported)
        {
            surface = default;
            int samples = 0, centerSurface = Unknown, sphereSurface = Unknown;
            float support = float.MinValue;

            if (TrySweep(feet, radius * SphereScale, feet.y + MaxAboveFeet, out RaycastHit contact))
            {
                sphereSurface = ResolveHit(SurfaceHitAt(contact), bindings);
                AddSample(ref samples, ref support, contact.point.y, sphereSurface);
            }

            for (int i = 0; i <= RingRays; i++)
            {
                Vector3 offset = i == 0 ? Vector3.zero
                    : Quaternion.Euler(0f, 360f / RingRays * i, 0f) * new Vector3(radius * RingScale, 0f, 0f);
                if (!TryHit(feet + offset, feet.y + MaxAboveFeet, out RaycastHit hit)) continue;

                int s = ResolveHit(hit, bindings);
                if (i == 0) centerSurface = s;
                AddSample(ref samples, ref support, hit.point.y, s);
            }
            supported = samples > 0;
            if (samples == 0) return false;

            System.Array.Clear(Votes, 0, Votes.Length);
            for (int i = 0; i < samples; i++)
            {
                if (SampleHeight[i] < support - SupportTolerance || SampleSurface[i] == Unknown) continue;
                Votes[SampleSurface[i]]++;
            }

            int best = Unknown, bestVotes = 0;
            for (int s = 0; s < Votes.Length; s++)
            {
                if (Votes[s] == 0 || Votes[s] < bestVotes) continue;
                if (Votes[s] == bestVotes && !(s == centerSurface || (s == sphereSurface && best != centerSurface))) continue;
                best = s;
                bestVotes = Votes[s];
            }
            if (best == Unknown) return false;
            surface = (GroundSurface)best;
            return true;
        }

        private static void AddSample(ref int samples, ref float support, float height, int surfaceIndex)
        {
            SampleHeight[samples] = height;
            SampleSurface[samples] = surfaceIndex;
            support = Mathf.Max(support, height);
            samples++;
        }

        private static bool TrySweep(Vector3 feet, float radius, float maxY, out RaycastHit result)
        {
            const float lift = 0.1f;
            int count = Physics.SphereCastNonAlloc(feet + Vector3.up * (radius + lift), radius, Vector3.down, Hits,
                lift + ProbeDown, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);

            int best = -1;
            for (int i = 0; i < count; i++)
            {
                // distance 0 = overlapping at start (a wall the capsule touches), no contact point.
                if (Hits[i].collider is CharacterController || Hits[i].distance <= 0f || Hits[i].point.y > maxY) continue;
                if (best < 0 || Hits[i].distance < Hits[best].distance) best = i;
            }
            result = best >= 0 ? Hits[best] : default;
            return best >= 0;
        }

        // Sweep hits may lack a triangle; a short ray into the contact face gives the exact one (submesh = material).
        private static RaycastHit SurfaceHitAt(RaycastHit contact)
        {
            var ray = new Ray(contact.point + contact.normal * 0.05f, -contact.normal);
            return contact.collider.Raycast(ray, out RaycastHit face, 0.1f) ? face : contact;
        }

        private static bool TryHit(Vector3 origin, float maxY, out RaycastHit result)
        {
            int count = Physics.RaycastNonAlloc(origin + Vector3.up * ProbeUp, Vector3.down, Hits, ProbeUp + ProbeDown,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);

            int best = -1;
            for (int i = 0; i < count; i++)
            {
                if (Hits[i].collider is CharacterController || Hits[i].point.y > maxY) continue;
                if (best < 0 || Hits[i].distance < Hits[best].distance) best = i;
            }
            result = best >= 0 ? Hits[best] : default;
            return best >= 0;
        }

        /// <summary>Surface of one hit: GroundSurfaceTag first, then the material binding. False = unbound.</summary>
        public static bool TryGetSurface(in RaycastHit hit, GroundSurfaceMaterialsSO bindings, out GroundSurface surface)
        {
            int s = hit.collider != null ? ResolveHit(hit, bindings) : Unknown;
            surface = s == Unknown ? default : (GroundSurface)s;
            return s != Unknown;
        }

        private static int ResolveHit(RaycastHit hit, GroundSurfaceMaterialsSO bindings)
        {
            if (hit.collider.TryGetComponent(out GroundSurfaceTag tag)) return (int)tag.Surface;
            Mesh mesh = hit.collider is MeshCollider meshCollider ? meshCollider.sharedMesh : null;
            return bindings != null && bindings.TryGetSurface(GetHitMaterial(hit), mesh, hit.triangleIndex, out GroundSurface s) ? (int)s : Unknown;
        }

        private static Material GetHitMaterial(RaycastHit hit)
        {
            if (!hit.collider.TryGetComponent(out Renderer renderer)) return null;
            renderer.GetSharedMaterials(Materials);
            if (Materials.Count == 0) return null;
            if (Materials.Count == 1 || hit.collider is not MeshCollider meshCollider || meshCollider.sharedMesh == null)
                return Materials[0];

            int submesh = SubmeshOfTriangle(meshCollider.sharedMesh, hit.triangleIndex);
            return Materials[Mathf.Min(submesh, Materials.Count - 1)];
        }

        // triangleIndex counts through the submeshes in order (Mesh.triangles layout).
        private static int SubmeshOfTriangle(Mesh mesh, int triangleIndex)
        {
            if (triangleIndex < 0) return 0;
            int first = 0;
            for (int i = 0; i < mesh.subMeshCount; i++)
            {
                first += mesh.GetSubMesh(i).indexCount / 3;
                if (triangleIndex < first) return i;
            }
            return 0;
        }
    }
}
