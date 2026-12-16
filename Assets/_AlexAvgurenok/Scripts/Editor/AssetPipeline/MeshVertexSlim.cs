using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Shrinks the vertex layout of a builder-generated mesh asset before it is saved. Those meshes stay Read/Write
    /// (runtime code reads them), and Unity's "Optimize Mesh Data" and vertex compression skip readable meshes, so
    /// whatever layout the builder wrote ships as is. Mesh API calls like SetColors(List&lt;Color&gt;) produce
    /// Float32x4 colors and copied FBX data keeps tangents nobody samples.
    /// Per channel, only where the result is exact or provably below what the screen can show:
    /// - colors to UNorm8x4 (FBX colors are 8-bit already, so the kit palette index in alpha survives exactly);
    /// - normals to Float16x4 (error below 2.5e-4 per component: no visible lighting or snow change);
    /// - UV channels to Float16x2 only if every value round-trips bit-exactly (the forest palette index in uv3.x is an
    ///   integer), and uv0 also when its worst error stays under 1/8 texel of the largest texture the materials sample
    ///   (texture size x tiling); unknown materials keep Float32;
    /// - tangents dropped unless a material has _NORMALMAP; 16-bit indices when they fit.
    /// Positions stay Float32: station modules and tiles must meet bit-identically at the seams.
    /// Never Unity mesh compression here: it quantizes every channel, including the palette index (cc19dcf9).
    /// Skinned meshes and blend shapes are left alone.
    /// </summary>
    internal static class MeshVertexSlim
    {
        private const float UvErrorTexels = 1f / 8f;

        /// <param name="halfFormats">False keeps every channel format (only tangents, Float32 colors and index width
        /// change): for a mesh whose bytes repeat a source FBX in the build, which Brotli dedupes (CarrierWreck), or one
        /// that gets Unity mesh compression (the editor silently resets m_MeshCompression to Off on save when a channel
        /// is Float16).</param>
        public static void Apply(Mesh mesh, IReadOnlyList<Material> materials, bool halfFormats = true)
        {
            if (mesh.blendShapeCount > 0) return;
            bool keepTangents = false;
            if (materials != null)
                foreach (Material m in materials)
                    keepTangents |= m != null && m.IsKeywordEnabled("_NORMALMAP");

            int n = mesh.vertexCount;
            var uvs = new List<Vector4>[8];
            var dims = new int[8];
            for (int ch = 0; ch < 8; ch++)
            {
                dims[ch] = mesh.HasVertexAttribute(VertexAttribute.TexCoord0 + ch) ? mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord0 + ch) : 0;
                if (dims[ch] == 0) continue;
                uvs[ch] = new List<Vector4>(n);
                mesh.GetUVs(ch, uvs[ch]);
            }
            float uv0Budget = UvErrorTexels / TexelsPerUv(materials);

            VertexAttributeDescriptor[] src = mesh.GetVertexAttributes();
            var layout = new List<VertexAttributeDescriptor>(src.Length);
            bool changed = false;
            foreach (VertexAttributeDescriptor a in src)
            {
                if (a.attribute is VertexAttribute.BlendWeight or VertexAttribute.BlendIndices) return;
                if (a.attribute == VertexAttribute.Tangent && !keepTangents) { changed = true; continue; }
                VertexAttributeFormat format = a.format;
                int dimension = a.dimension;
                if (a.attribute == VertexAttribute.Color && a.format != VertexAttributeFormat.UNorm8)
                    (format, dimension) = (VertexAttributeFormat.UNorm8, 4);
                else if (!halfFormats) { }
                else if (a.attribute == VertexAttribute.Normal && a.format == VertexAttributeFormat.Float32)
                    (format, dimension) = (VertexAttributeFormat.Float16, 4);
                else if (a.attribute >= VertexAttribute.TexCoord0 && a.attribute <= VertexAttribute.TexCoord7
                         && a.format == VertexAttributeFormat.Float32 && a.dimension == 2)
                {
                    int ch = a.attribute - VertexAttribute.TexCoord0;
                    if (HalfFits(uvs[ch], ch == 0 ? uv0Budget : 0f)) format = VertexAttributeFormat.Float16;
                }
                if (format == a.format && dimension == a.dimension) { layout.Add(a); continue; }
                layout.Add(new VertexAttributeDescriptor(a.attribute, format, dimension, a.stream));
                changed = true;
            }
            bool shrinkIndices = mesh.indexFormat == IndexFormat.UInt32 && n <= 65535;
            if (!changed && !shrinkIndices) return;

            Bounds bounds = mesh.bounds;
            // SetVertexBufferParams converts the existing vertex data to the new layout (same rounding as
            // Mathf.FloatToHalf). Never re-set channels afterwards: SetUVs/SetNormals with Vector lists switch the
            // channel back to Float32.
            if (changed) mesh.SetVertexBufferParams(n, layout.ToArray());
            if (shrinkIndices)
            {
                int subs = mesh.subMeshCount;
                var tris = new List<int>[subs];
                var topo = new MeshTopology[subs];
                for (int s = 0; s < subs; s++) { tris[s] = new List<int>(); mesh.GetIndices(tris[s], s); topo[s] = mesh.GetTopology(s); }
                mesh.indexFormat = IndexFormat.UInt16;
                mesh.subMeshCount = subs;
                for (int s = 0; s < subs; s++) mesh.SetIndices(tris[s], topo[s], s, false);
            }
            mesh.bounds = bounds;
        }

        /// <summary>
        /// Texels per UV unit of the most detailed texture any material samples (size x tiling, all texture properties).
        /// Unknown (no materials, a missing one, no textures): infinity, so uv0 keeps Float32.
        /// </summary>
        private static float TexelsPerUv(IReadOnlyList<Material> materials)
        {
            if (materials == null || materials.Count == 0) return float.PositiveInfinity;
            float best = 0f;
            foreach (Material m in materials)
            {
                if (m == null) return float.PositiveInfinity;
                foreach (int id in m.GetTexturePropertyNameIDs())
                {
                    Texture t = m.GetTexture(id);
                    if (t == null) continue;
                    Vector2 tiling = m.GetTextureScale(id);
                    best = Mathf.Max(best, t.width * Mathf.Abs(tiling.x), t.height * Mathf.Abs(tiling.y));
                }
            }
            return best > 0f ? best : float.PositiveInfinity;
        }

        /// <summary>True if every x/y survives Float16 with an error below <paramref name="budget"/> (0 = bit-exact).</summary>
        private static bool HalfFits(List<Vector4> values, float budget)
        {
            foreach (Vector4 v in values)
                if (!HalfOk(v.x, budget) || !HalfOk(v.y, budget)) return false;
            return true;
        }

        private static bool HalfOk(float x, float budget)
        {
            float h = Mathf.HalfToFloat(Mathf.FloatToHalf(x));
            return budget > 0f ? Mathf.Abs(h - x) < budget : h == x;
        }
    }
}
