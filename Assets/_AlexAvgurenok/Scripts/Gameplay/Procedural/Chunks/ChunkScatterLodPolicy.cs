using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Pulls vendor LOD thresholds (tuned for 1080p and km views) in to IRON MAW distances: 270p, 115 m draw sphere, fog.
    /// Distances are meters for a scale-1 instance at the player FOV and lodBias 1; they become screen-relative heights,
    /// so instance scale, FOV and lodBias still work. A threshold only ever moves closer, never further.
    /// </summary>
    internal static class ChunkScatterLodPolicy
    {
        /// <summary>lodBias / (2 tan(fov/2)) at the player camera FOV 67.4.</summary>
        private const float ReferenceK = 0.75f;
        /// <summary>A last LOD with this many triangles or fewer is a billboard: kept to the draw distance.</summary>
        private const int BillboardMaxTriangles = 64;
        /// <summary>LODGroup size that splits trees from bushes, m.</summary>
        private const float TreeMinSize = 7f;
        /// <summary>Reference tree size for the distance scale, m; bigger trees switch a bit later.</summary>
        private const float TreeReferenceSize = 15f;

        private const float TreeLod1Distance = 25f;
        private const float TreeBillboardDistance = 50f;
        private const float BushLod1Distance = 12f;
        private const float BushBillboardDistance = 30f;

        /// <summary>Props without a billboard vanish at size * this, clamped to [PropMinCull, PropMaxCull].</summary>
        private const float PropCullPerMeter = 14f;
        private const float PropMinCull = 25f;
        private const float PropMaxCull = 80f;
        /// <summary>The first detail switch of a prop happens at this share of its cull distance.</summary>
        private const float PropLod1Share = 0.4f;
        /// <summary>Bigger objects (mountains, landmarks) keep their own thresholds.</summary>
        private const float MaxManagedSize = 60f;

        public static void Apply(ChunkScatterLod[] lods, float size)
        {
            if (lods.Length == 0 || size <= 0f || size > MaxManagedSize) return;
            if (lods.Length >= 2 && Triangles(lods[^1]) <= BillboardMaxTriangles)
            {
                bool tree = size >= TreeMinSize;
                float scale = tree ? Mathf.Clamp(size / TreeReferenceSize, 0.7f, 1.5f) : 1f;
                float billboardAt = (tree ? TreeBillboardDistance : BushBillboardDistance) * scale;
                float lod1At = (tree ? TreeLod1Distance : BushLod1Distance) * scale;
                Pull(lods, lods.Length - 2, billboardAt, size); // last real mesh hands over to the billboard
                if (lods.Length >= 3) Pull(lods, 0, lod1At, size);
                lods[^1].MinRelativeHeight = 0f; // billboard to the draw distance
            }
            else
            {
                float cullAt = Mathf.Clamp(size * PropCullPerMeter, PropMinCull, PropMaxCull);
                Pull(lods, lods.Length - 1, cullAt, size);
                if (lods.Length >= 2) Pull(lods, 0, cullAt * PropLod1Share, size);
            }
            // Keep thresholds descending after clamping.
            for (int i = 1; i < lods.Length; i++)
                lods[i].MinRelativeHeight = Mathf.Min(lods[i].MinRelativeHeight, lods[i - 1].MinRelativeHeight);
        }

        /// <summary>LOD <paramref name="index"/> ends no later than <paramref name="distance"/> m.</summary>
        private static void Pull(ChunkScatterLod[] lods, int index, float distance, float size)
        {
            float height = size * ReferenceK / distance;
            lods[index].MinRelativeHeight = Mathf.Max(lods[index].MinRelativeHeight, height);
        }

        private static int Triangles(ChunkScatterLod lod)
        {
            int total = 0;
            foreach (ChunkScatterPart part in lod.Parts) total += (int)(part.Mesh.GetIndexCount(part.SubMesh) / 3);
            return total;
        }
    }
}
