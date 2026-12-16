using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Result of extracting one collider's centerline, tagged with which kind of piece it came from.</summary>
    public readonly struct ExtractedCenterline
    {
        public readonly List<Vector3> Points;
        public readonly bool IsVertical;

        public ExtractedCenterline(List<Vector3> points, bool isVertical)
        {
            Points = points;
            IsVertical = isVertical;
        }
    }

    /// <summary>
    /// Extracts centerline points from a single rail piece's mesh colliders.
    /// Rail pieces from the asset export TWO colliders per piece: a flat "deck" collider
    /// and a thin "vertical" collider standing on top of it (base of the vertical one
    /// sits exactly on the track centerline — this is the most reliable geometric anchor).
    ///
    /// Classification and bin spacing are BOTH scale-invariant (independent of how long
    /// the mesh is in Z) — critical when a single collider spans thousands of meters,
    /// where the mesh's overall bounds.size.y (total elevation change) can dwarf its
    /// bounds.size.x (track gauge), making whole-mesh aspect ratio classification unreliable.
    /// </summary>
    public static class TrainWayPointExtractor
    {
        // Vertical piece: a cross-sectional slice is taller (Y) than wide (X). Empirical ratio.
        private const float VerticalAspectRatio = 1.5f;

        // Absolute half-width IN METERS of each Z-slice sampled for classification — NOT a
        // fraction of total length. A fraction would re-introduce the original scale bug:
        // on an 8000m mesh, even a 2% slice is 160m wide, long enough for the path's own
        // elevation change within the slice to swamp the true local cross-section shape.
        private const float ClassificationSliceHalfWidthMeters = 1.5f;

        // Minimum vertices required in a single slice before trusting its vote.
        private const int MinVertsForClassification = 3;

        // Classify at several points along the mesh's length and take a majority vote —
        // a single sample point could land on a local geometry glitch (e.g. right at a
        // seam between two rail collider pieces) and misclassify the whole piece.
        private const int ClassificationSampleCount = 7;

        // Absolute margin IN METERS above each bin's own local-lowest vertex — vertices within
        // this margin of that LOCAL minimum are averaged to anchor the centerline at that bin.
        // Local (per-bin), not a fraction of the whole mesh's Y range — see BinByZThenTakeLocalLowest.
        private const float LowestVertexLocalMarginMeters = 0.3f;

        // Target distance in meters between extracted centerline points — NOT a fixed bin count,
        // so extraction density stays consistent whether a collider spans 500m or 8000m.
        private const float TargetPointSpacingMeters = 5f;

        public static ExtractedCenterline ExtractCenterline(MeshCollider collider)
        {
            if (collider == null || collider.sharedMesh == null)
                return new ExtractedCenterline(new List<Vector3>(), false);

            Mesh mesh = collider.sharedMesh;
            Vector3[] verts = mesh.vertices;

            bool isVertical = ClassifyByMultiSliceVote(verts, mesh.bounds);

            List<Vector3> points = isVertical
                ? ExtractFromVerticalPiece(verts, mesh.bounds, collider.transform)
                : ExtractFromDeckPiece(verts, mesh.bounds, collider.transform);

            return new ExtractedCenterline(points, isVertical);
        }

        /// <summary>
        /// Classifies by the SHAPE OF SEVERAL CROSS-SECTIONS spread along the mesh's length,
        /// majority-voted — a deck's cross-section is wide/flat regardless of total path length,
        /// while a vertical spine's cross-section is narrow/tall. Scale-invariant by construction,
        /// and robust to a single glitchy sample point (e.g. a seam between two rail pieces).
        /// </summary>
        private static bool ClassifyByMultiSliceVote(Vector3[] verts, Bounds bounds)
        {
            int verticalVotes = 0;
            int validVotes = 0;

            for (int i = 0; i < ClassificationSampleCount; i++)
            {
                float t = (i + 1f) / (ClassificationSampleCount + 1f); // avoid exact ends
                float sampleZ = Mathf.Lerp(bounds.min.z, bounds.max.z, t);

                if (TryClassifySlice(verts, sampleZ, out bool isVertical))
                {
                    validVotes++;
                    if (isVertical) verticalVotes++;
                }
            }

            if (validVotes == 0)
                return bounds.size.y > bounds.size.x * VerticalAspectRatio; // fallback: too sparse everywhere

            return verticalVotes > validVotes / 2;
        }

        private static bool TryClassifySlice(Vector3[] verts, float centerZ, out bool isVertical)
        {
            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            int sampled = 0;

            foreach (Vector3 v in verts)
            {
                if (Mathf.Abs(v.z - centerZ) > ClassificationSliceHalfWidthMeters) continue;

                minX = Mathf.Min(minX, v.x); maxX = Mathf.Max(maxX, v.x);
                minY = Mathf.Min(minY, v.y); maxY = Mathf.Max(maxY, v.y);
                sampled++;
            }

            if (sampled < MinVertsForClassification)
            {
                isVertical = false;
                return false;
            }

            float sliceWidth = Mathf.Max(maxX - minX, 0.0001f);
            float sliceHeight = maxY - minY;
            isVertical = sliceHeight > sliceWidth * VerticalAspectRatio;
            return true;
        }

        /// <summary>
        /// Vertical piece (e.g. a sparse truss/lattice): bin vertices along Z FIRST, then take
        /// the lowest-Y vertices WITHIN EACH BIN (local minimum), not a global-mesh threshold.
        ///
        /// A global "lowest 10% of the whole mesh's Y range" threshold breaks on a hilly path:
        /// the mesh's global min-Y sits at the path's lowest point, so "lowest 10% globally"
        /// only captures vertices near that one low spot — everywhere else on the path, the
        /// truss's local base sits well above that global threshold and gets filtered out
        /// entirely, leaving a centerline covering a few hundred meters instead of the
        /// whole route. Filtering PER BIN fixes this: each bin's own local low point anchors
        /// correctly regardless of where that bin sits in the path's overall elevation profile.
        /// </summary>
        private static List<Vector3> ExtractFromVerticalPiece(Vector3[] verts, Bounds bounds, Transform t)
        {
            int binCount = ComputeBinCount(bounds.size.z);
            return BinByZThenTakeLocalLowest(verts, t, binCount);
        }

        /// <summary>
        /// Deck piece (fallback when no paired vertical collider exists): bin ALL vertices
        /// along local Z, average X/Y per bin → centerline runs along the middle of the deck.
        /// </summary>
        private static List<Vector3> ExtractFromDeckPiece(Vector3[] verts, Bounds bounds, Transform t)
        {
            int binCount = ComputeBinCount(bounds.size.z);
            return BinAndAverageAlongZ(new List<Vector3>(verts), t, binCount);
        }

        /// <summary>
        /// Adaptive bin count so point density stays ~TargetPointSpacingMeters regardless of
        /// whether this collider covers 500m or 8000m — fixes the old fixed-24-bins scale bug.
        /// </summary>
        private static int ComputeBinCount(float lengthZ)
        {
            return Mathf.Max(2, Mathf.CeilToInt(lengthZ / TargetPointSpacingMeters));
        }

        /// <summary>
        /// Bins vertices by Z, then within each bin keeps only vertices near THAT BIN's own
        /// lowest Y (not a mesh-wide threshold) before averaging — see ExtractFromVerticalPiece.
        /// </summary>
        private static List<Vector3> BinByZThenTakeLocalLowest(Vector3[] verts, Transform t, int binCount)
        {
            var buckets = BucketVertsByZ(verts, binCount, out float minZ, out float range);

            var result = new List<Vector3>();
            for (int i = 0; i < binCount; i++)
            {
                if (buckets[i].Count == 0) continue;

                float localMinY = float.MaxValue;
                foreach (Vector3 v in buckets[i])
                    if (v.y < localMinY) localMinY = v.y;

                float localThreshold = localMinY + LowestVertexLocalMarginMeters;

                Vector3 sum = Vector3.zero;
                int count = 0;
                foreach (Vector3 v in buckets[i])
                {
                    if (v.y > localThreshold) continue;
                    sum += v;
                    count++;
                }

                if (count == 0) continue;
                result.Add(t.TransformPoint(sum / count));
            }

            return result;
        }

        private static List<Vector3> BinAndAverageAlongZ(List<Vector3> localVerts, Transform t, int binCount)
        {
            var result = new List<Vector3>();
            if (localVerts.Count == 0) return result;

            var buckets = BucketVertsByZ(localVerts.ToArray(), binCount, out _, out _);

            for (int i = 0; i < binCount; i++)
            {
                if (buckets[i].Count == 0) continue;

                Vector3 sum = Vector3.zero;
                foreach (Vector3 v in buckets[i]) sum += v;
                result.Add(t.TransformPoint(sum / buckets[i].Count));
            }

            return result;
        }

        private static List<Vector3>[] BucketVertsByZ(Vector3[] verts, int binCount, out float minZ, out float range)
        {
            minZ = float.MaxValue;
            float maxZ = float.MinValue;
            foreach (Vector3 v in verts)
            {
                if (v.z < minZ) minZ = v.z;
                if (v.z > maxZ) maxZ = v.z;
            }
            range = Mathf.Max(maxZ - minZ, 0.0001f);

            var buckets = new List<Vector3>[binCount];
            for (int i = 0; i < binCount; i++) buckets[i] = new List<Vector3>();

            foreach (Vector3 v in verts)
            {
                int bin = Mathf.Clamp(Mathf.FloorToInt((v.z - minZ) / range * binCount), 0, binCount - 1);
                buckets[bin].Add(v);
            }

            return buckets;
        }
    }
}