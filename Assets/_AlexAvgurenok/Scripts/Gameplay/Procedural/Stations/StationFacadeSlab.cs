using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Far LOD of one plain facade column, made at build time from its modules (no art): per module band (base, each
    /// tier, top) one quad on the plane of the module's largest outward face, colored by that face's first vertex (UV,
    /// vertex color = atlas palette index), plus a horizontal step where neighbor bands sit at a different depth
    /// (Overhang leans out). Column space: the segment spans x in [-Segment, 0], outward = -z. A few dozen triangles.
    /// </summary>
    public static class StationFacadeSlab
    {
        /// <summary>A module of the column and the height its band ends at (the first band starts at its own bottom).</summary>
        public readonly struct Band
        {
            public readonly Transform Module;
            public readonly float Top;

            public Band(Transform module, float top)
            {
                Module = module;
                Top = top;
            }
        }

        private struct Face
        {
            public Vector3 Point;
            public Vector3 Normal; // yz only, normalized, outward (z < 0)
            public Material Material;
            public Mesh Mesh;
            public int Vertex;
        }

        private const float MinOutward = 0.5f;
        private const float MinStep = 0.05f;
        private const int UvChannels = 4;

        /// <summary>Null when no band has an outward face (nothing to stand in for the column far away).</summary>
        public static Mesh Build(Transform column, IReadOnlyList<Band> bands, out Material[] materials)
        {
            materials = null;
            Matrix4x4 toColumn = column.worldToLocalMatrix;
            var faces = new List<(Face Face, float Y0, float Y1)>();
            float y0 = float.NaN;
            foreach (Band band in bands)
            {
                if (band.Module == null) continue;
                if (float.IsNaN(y0)) y0 = BottomOf(band.Module, toColumn);
                if (TryLargestFace(band.Module, toColumn, out Face face)) faces.Add((face, y0, band.Top));
                y0 = band.Top;
            }
            if (faces.Count == 0) return null;

            var quads = new SlabQuads();
            float x0 = -StationLayout.Segment;
            for (int i = 0; i < faces.Count; i++)
            {
                (Face f, float bottom, float top) = faces[i];
                float zBottom = DepthAt(f, bottom), zTop = DepthAt(f, top);
                quads.Add(f, new Vector3(x0, bottom, zBottom), new Vector3(x0, top, zTop), new Vector3(0f, top, zTop),
                    new Vector3(0f, bottom, zBottom), f.Normal);
                if (i + 1 >= faces.Count) continue;

                // Step to the next band at the shared height: faces down when the upper band sits farther out.
                Face up = faces[i + 1].Face;
                float zNext = DepthAt(up, top);
                if (Mathf.Abs(zNext - zTop) < MinStep) continue;
                Vector3 normal = zNext < zTop ? Vector3.down : Vector3.up;
                quads.Add(up, new Vector3(x0, top, zTop), new Vector3(x0, top, zNext), new Vector3(0f, top, zNext),
                    new Vector3(0f, top, zTop), normal);
            }
            return quads.ToMesh($"{column.name}_FarSlab", out materials);
        }

        private static float DepthAt(in Face f, float y) => f.Point.z - f.Normal.y / f.Normal.z * (y - f.Point.y);

        private static float BottomOf(Transform module, Matrix4x4 toColumn)
        {
            float bottom = float.PositiveInfinity;
            foreach (MeshFilter mf in module.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null) continue;
                Bounds b = mf.sharedMesh.bounds;
                Matrix4x4 m = toColumn * mf.transform.localToWorldMatrix;
                for (int c = 0; c < 8; c++)
                {
                    var corner = new Vector3((c & 1) == 0 ? b.min.x : b.max.x, (c & 2) == 0 ? b.min.y : b.max.y, (c & 4) == 0 ? b.min.z : b.max.z);
                    bottom = Mathf.Min(bottom, m.MultiplyPoint3x4(corner).y);
                }
            }
            return float.IsInfinity(bottom) ? 0f : bottom;
        }

        private static bool TryLargestFace(Transform module, Matrix4x4 toColumn, out Face best)
        {
            best = default;
            float bestArea = 0f;
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            var shared = new List<Material>();
            foreach (MeshFilter mf in module.GetComponentsInChildren<MeshFilter>(true))
            {
                Mesh mesh = mf.sharedMesh;
                if (mesh == null || !mesh.isReadable || !mf.TryGetComponent(out MeshRenderer r)) continue;
                r.GetSharedMaterials(shared);
                mesh.GetVertices(vertices);
                Matrix4x4 m = toColumn * mf.transform.localToWorldMatrix;
                for (int s = 0; s < Mathf.Min(mesh.subMeshCount, shared.Count); s++)
                {
                    if (shared[s] == null || mesh.GetTopology(s) != MeshTopology.Triangles) continue;
                    mesh.GetTriangles(triangles, s);
                    for (int t = 0; t + 2 < triangles.Count; t += 3)
                    {
                        Vector3 a = m.MultiplyPoint3x4(vertices[triangles[t]]);
                        Vector3 b = m.MultiplyPoint3x4(vertices[triangles[t + 1]]);
                        Vector3 c = m.MultiplyPoint3x4(vertices[triangles[t + 2]]);
                        Vector3 cross = Vector3.Cross(b - a, c - a);
                        float area = cross.magnitude;
                        if (area <= bestArea || -cross.z < MinOutward * area) continue;
                        bestArea = area;
                        best = new Face
                        {
                            Point = (a + b + c) / 3f,
                            Normal = new Vector3(0f, cross.y, cross.z).normalized,
                            Material = shared[s],
                            Mesh = mesh,
                            Vertex = triangles[t],
                        };
                    }
                }
            }
            return bestArea > 0f;
        }

        /// <summary>Quads grouped by material, each vertex carrying the attributes of its face's sample vertex.</summary>
        private sealed class SlabQuads
        {
            private readonly List<Vector3> _positions = new();
            private readonly List<Vector3> _normals = new();
            private readonly List<Color> _colors = new();
            private readonly List<Vector4>[] _uvs = new List<Vector4>[UvChannels];
            private readonly List<Material> _materials = new();
            private readonly List<List<int>> _indices = new();
            private readonly List<Color> _colorScratch = new();
            private readonly List<Vector4> _uvScratch = new();
            private bool _hasColors;
            private readonly bool[] _hasUv = new bool[UvChannels];

            public SlabQuads()
            {
                for (int i = 0; i < UvChannels; i++) _uvs[i] = new List<Vector4>();
            }

            public void Add(in Face face, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 normal)
            {
                int start = _positions.Count;
                Color color = Color.white;
                if (face.Mesh.HasVertexAttribute(VertexAttribute.Color))
                {
                    face.Mesh.GetColors(_colorScratch);
                    color = _colorScratch[face.Vertex];
                    _hasColors = true;
                }
                for (int ch = 0; ch < UvChannels; ch++)
                {
                    Vector4 uv = Vector4.zero;
                    if (face.Mesh.HasVertexAttribute(VertexAttribute.TexCoord0 + ch))
                    {
                        face.Mesh.GetUVs(ch, _uvScratch);
                        uv = _uvScratch[face.Vertex];
                        _hasUv[ch] = true;
                    }
                    for (int v = 0; v < 4; v++) _uvs[ch].Add(uv);
                }
                foreach (Vector3 p in new[] { p0, p1, p2, p3 })
                {
                    _positions.Add(p);
                    _normals.Add(normal);
                    _colors.Add(color);
                }

                int m = _materials.IndexOf(face.Material);
                if (m < 0)
                {
                    _materials.Add(face.Material);
                    _indices.Add(new List<int>());
                    m = _materials.Count - 1;
                }
                // Unity front faces: cross(b - a, c - a) points at the viewer.
                bool flip = Vector3.Dot(Vector3.Cross(p1 - p0, p2 - p0), normal) < 0f;
                _indices[m].AddRange(flip
                    ? new[] { start, start + 2, start + 1, start, start + 3, start + 2 }
                    : new[] { start, start + 1, start + 2, start, start + 2, start + 3 });
            }

            public Mesh ToMesh(string name, out Material[] materials)
            {
                var mesh = new Mesh { name = name };
                mesh.SetVertices(_positions);
                mesh.SetNormals(_normals);
                if (_hasColors) mesh.SetColors(_colors);
                for (int ch = 0; ch < UvChannels; ch++)
                    if (_hasUv[ch]) mesh.SetUVs(ch, _uvs[ch]);
                mesh.subMeshCount = _materials.Count;
                for (int i = 0; i < _materials.Count; i++) mesh.SetTriangles(_indices[i], i);
                mesh.RecalculateBounds();
                mesh.UploadMeshData(true);
                materials = _materials.ToArray();
                return mesh;
            }
        }
    }
}
