using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Shore tile meshes: rounded marching squares over the CoastLayout corner mask. The shore crosses a cell edge
    /// ShoreOffset past its midpoint toward the lake corner, so a rail tile's cut follows its centerline and any two
    /// neighbors agree on the crossing. Four canonical shapes cover every partial mask by 90 degree rotation:
    /// convex (1 land corner), edge (2 adjacent), saddle (2 diagonal), concave (3).
    ///
    /// Submesh 0 = flat land at y 0, submesh 1 = bank sloping down to the ice. Cell edge vertices sit every
    /// TileSize / EdgeSubdivisions like the full ground tile, so PSX vertex snapping opens no T-junction cracks.
    /// The same mesh feeds the MeshCollider (baked once per mesh).
    /// </summary>
    public sealed class CoastMeshes : IDisposable
    {
        public const int EdgeSubdivisions = 8;
        // Bank runs a little under the ice so the seam never shows a gap.
        private const float BankSkirt = 0.15f;
        private const float UvMeters = 8f;

        private enum Shape { Convex, Edge, Saddle, Concave }

        private readonly float _h;
        private readonly CoastSettings _settings;
        private readonly Mesh[] _meshes = new Mesh[4];
        private readonly float _band;
        private readonly float _trim;

        // Edge crossing past the midpoint toward the lake corner; negative for the short shore.
        private float Offset => _band > 0f ? _band - _h : _settings.ShoreOffset;

        /// <param name="bandWidth">0 = normal shore. Above 0 = short shore: land only within bandWidth of the land corners and
        /// land edges (crossings bandWidth from the land corner), used where the neighbour tile should be just a thin bank.</param>
        /// <param name="trimWidth">0 = off. Above 0 = trimmed track tile: land only within trimWidth of the normal (right) shore,
        /// a second bank closes the left side. Edges stay at x in [c - trimWidth, c], so neighbours agree.</param>
        public CoastMeshes(float tileSize, CoastSettings settings, float bandWidth = 0f, float trimWidth = 0f)
        {
            _h = tileSize * 0.5f;
            _settings = settings;
            _band = bandWidth;
            _trim = trimWidth > 0f ? Mathf.Min(trimWidth, tileSize * 0.5f + settings.ShoreOffset - 1f) : 0f;
            foreach (Shape shape in Enum.GetValues(typeof(Shape)))
                _meshes[(int)shape] = Build(shape);
        }

        public void Dispose()
        {
            foreach (Mesh mesh in _meshes)
            {
                if (mesh == null) continue;
                if (Application.isPlaying) UnityEngine.Object.Destroy(mesh);
                else UnityEngine.Object.DestroyImmediate(mesh);
            }
        }

        /// <summary>Mesh and yaw for a partial mask (1..14); false for all-lake or all-land.</summary>
        public bool TryGet(int mask, out Mesh mesh, out float yaw)
        {
            mesh = null;
            if (!TryResolve(mask, out Shape shape, out int r))
            {
                yaw = 0f;
                return false;
            }
            mesh = _meshes[(int)shape];
            yaw = r * 90f;
            return true;
        }

        /// <summary>Whether a cell-local point (x right, y forward, cell center at 0) lies on the flat land top of a mask.</summary>
        public static bool ShapeContains(int mask, Vector2 local, float h, float shoreOffset, float bandWidth = 0f, float trimWidth = 0f)
        {
            if (mask <= 0) return false;
            if (mask >= 15) return true;
            if (!TryResolve(mask, out Shape shape, out int r)) return false;

            // Undo the cell yaw (r * 90, clockwise from above) to test against the canonical shape.
            Vector2 p = local;
            for (int i = 0; i < r; i++) p = new Vector2(-p.y, p.x);
            if (trimWidth > 0f)
            {
                float w = Mathf.Min(trimWidth, h + shoreOffset - 1f);
                float dBl = Vector2.Distance(p, new Vector2(-h, -h));
                float dTr = Vector2.Distance(p, new Vector2(h, h));
                float dBr = Vector2.Distance(p, new Vector2(h, -h));
                float reach = h + shoreOffset;
                return shape switch
                {
                    Shape.Convex => dBl <= reach && dBl >= reach - w,
                    Shape.Edge => p.x <= shoreOffset && p.x >= shoreOffset - w,
                    Shape.Saddle => (dBl <= reach && dBl >= reach - w) || (dTr <= reach && dTr >= reach - w),
                    _ => dBr >= h - shoreOffset && dBr <= h - shoreOffset + w,
                };
            }
            float c = bandWidth > 0f ? bandWidth - h : shoreOffset;
            if (shape == Shape.Concave && bandWidth > 0f) return p.x <= -h + bandWidth || p.y >= h - bandWidth;
            return shape switch
            {
                Shape.Convex => Vector2.Distance(p, new Vector2(-h, -h)) <= h + c,
                Shape.Edge => p.x <= c,
                Shape.Saddle => Vector2.Distance(p, new Vector2(-h, -h)) <= h + c || Vector2.Distance(p, new Vector2(h, h)) <= h + c,
                _ => Vector2.Distance(p, new Vector2(h, -h)) >= h - c,
            };
        }

        private static bool TryResolve(int mask, out Shape shape, out int quarterTurns)
        {
            for (int r = 0; r < 4; r++)
            {
                switch (RotateClockwise(mask, 4 - r))
                {
                    case CoastLayout.BL: shape = Shape.Convex; break;
                    case CoastLayout.BL | CoastLayout.TL: shape = Shape.Edge; break;
                    case CoastLayout.BL | CoastLayout.TR: shape = Shape.Saddle; break;
                    case CoastLayout.BL | CoastLayout.TL | CoastLayout.TR: shape = Shape.Concave; break;
                    default: continue;
                }
                quarterTurns = r;
                return true;
            }
            shape = Shape.Convex;
            quarterTurns = 0;
            return false;
        }

        /// <summary>Corner bits after rotating the cell by yaw +90 (clockwise from above): BL -> TL -> TR -> BR -> BL.</summary>
        private static int RotateClockwise(int mask, int steps)
        {
            for (int i = 0; i < (steps & 3); i++)
            {
                int m = 0;
                if ((mask & CoastLayout.BL) != 0) m |= CoastLayout.TL;
                if ((mask & CoastLayout.TL) != 0) m |= CoastLayout.TR;
                if ((mask & CoastLayout.TR) != 0) m |= CoastLayout.BR;
                if ((mask & CoastLayout.BR) != 0) m |= CoastLayout.BL;
                mask = m;
            }
            return mask;
        }

        private Mesh Build(Shape shape)
        {
            var builder = new Builder(_settings.LakeDepth + BankSkirt, BankRun());
            float h = _h, c = Offset;
            int arc = Mathf.Max(4, _settings.ArcSegments);
            var bl = new Vector2(-h, -h);

            if (_trim > 0f)
            {
                BuildTrimmed(builder, shape, arc);
                return builder.ToMesh($"Coast_{shape}_Trim");
            }

            switch (shape)
            {
                case Shape.Convex:
                    AddConvex(builder, bl, 0f, arc);
                    break;
                case Shape.Saddle:
                    AddConvex(builder, bl, 0f, arc);
                    AddConvex(builder, new Vector2(h, h), 180f, arc);
                    break;
                case Shape.Edge:
                {
                    // Land x <= c; shore runs north along x = c.
                    var outline = new List<Vector2>();
                    AddEdgePoints(outline, new Vector2(c, -h), bl);         // south edge, east to west
                    AddEdgePoints(outline, bl, new Vector2(-h, h));         // west edge
                    AddEdgePoints(outline, new Vector2(-h, h), new Vector2(c, h)); // north edge
                    outline.RemoveAt(outline.Count - 1);
                    var shore = new List<Vector2>();
                    for (int i = 0; i <= EdgeSubdivisions; i++) shore.Add(new Vector2(c, Mathf.Lerp(h, -h, (float)i / EdgeSubdivisions)));
                    outline.AddRange(shore);
                    outline.RemoveAt(outline.Count - 1);
                    builder.AddFan(new Vector2((c - h) * 0.5f, 0f), outline);
                    builder.AddBank(shore, _ => Vector2.right);
                    break;
                }
                case Shape.Concave when _band > 0f:
                    AddConcaveBand(builder);
                    break;
                case Shape.Concave:
                {
                    // Cell minus a quarter disk of radius h - c at BR.
                    float r = h - c;
                    var center = new Vector2(h, -h);
                    var shore = ArcPoints(center, r, 90f, 180f, arc); // from (h, -c) to (c, -h)
                    var outline = new List<Vector2>();
                    AddEdgePoints(outline, new Vector2(c, -h), bl);
                    AddEdgePoints(outline, bl, new Vector2(-h, h));
                    AddEdgePoints(outline, new Vector2(-h, h), new Vector2(h, h));
                    AddEdgePoints(outline, new Vector2(h, h), new Vector2(h, -c));
                    outline.RemoveAt(outline.Count - 1);
                    outline.AddRange(shore);
                    outline.RemoveAt(outline.Count - 1);
                    // Fan center inside the TL quadrant: the whole outline, arc included, is visible from it.
                    builder.AddFan(new Vector2(-h * 0.5f, h * 0.5f), outline);
                    builder.AddBank(shore, p => (center - p).normalized);
                    break;
                }
            }

            Mesh mesh = builder.ToMesh($"Coast_{shape}");
            return mesh;
        }

        /// <summary>
        /// Trimmed track tile: a strip of width _trim between the normal shore (right side) and a cut line on the left,
        /// both with a bank. Strip ends sit on the cell edges at the same spots for every shape.
        /// </summary>
        private void BuildTrimmed(Builder builder, Shape shape, int arc)
        {
            float h = _h, c = _settings.ShoreOffset, w = _trim;
            switch (shape)
            {
                case Shape.Convex:
                    AddConvexStrip(builder, new Vector2(-h, -h), 0f, arc);
                    break;
                case Shape.Saddle:
                    AddConvexStrip(builder, new Vector2(-h, -h), 0f, arc);
                    AddConvexStrip(builder, new Vector2(h, h), 180f, arc);
                    break;
                case Shape.Edge:
                {
                    var shore = new List<Vector2>();
                    var cut = new List<Vector2>();
                    for (int i = 0; i <= EdgeSubdivisions; i++)
                    {
                        float y = Mathf.Lerp(h, -h, (float)i / EdgeSubdivisions);
                        shore.Add(new Vector2(c, y));
                        cut.Add(new Vector2(c - w, y));
                    }
                    builder.AddStrip(shore, cut);
                    builder.AddBank(shore, _ => Vector2.right);
                    builder.AddBank(cut, _ => Vector2.left);
                    break;
                }
                default:
                {
                    // Annulus around the lake corner BR: shore at h - c, cut at h - c + w.
                    var center = new Vector2(h, -h);
                    List<Vector2> shore = ArcPoints(center, h - c, 90f, 180f, arc);
                    List<Vector2> cut = ArcPoints(center, h - c + w, 90f, 180f, arc);
                    builder.AddStrip(shore, cut);
                    builder.AddBank(shore, p => (center - p).normalized);
                    builder.AddBank(cut, p => (p - center).normalized);
                    break;
                }
            }
        }

        /// <summary>Trimmed convex: annulus around a land corner, shore at h + c, cut w closer to the corner.</summary>
        private void AddConvexStrip(Builder builder, Vector2 corner, float startDeg, int arc)
        {
            float r = _h + _settings.ShoreOffset;
            List<Vector2> shore = ArcPoints(corner, r, startDeg, startDeg + 90f, arc);
            List<Vector2> cut = ArcPoints(corner, r - _trim, startDeg, startDeg + 90f, arc);
            builder.AddStrip(shore, cut);
            builder.AddBank(shore, p => (p - corner).normalized);
            builder.AddBank(cut, p => (corner - p).normalized);
        }

        /// <summary>Short-shore concave: an L of two bands along the land edges (left and top; lake corner BR).</summary>
        private void AddConcaveBand(Builder builder)
        {
            float h = _h, w = _band;
            var inner = new Vector2(-h + w, h - w);
            var shoreTop = new List<Vector2>();   // from the right edge west to the inner corner
            var shoreSide = new List<Vector2>();  // from the inner corner south to the bottom edge
            for (int i = 0; i <= EdgeSubdivisions; i++)
            {
                float t = (float)i / EdgeSubdivisions;
                shoreTop.Add(Vector2.Lerp(new Vector2(h, h - w), inner, t));
                shoreSide.Add(Vector2.Lerp(inner, new Vector2(-h + w, -h), t));
            }
            var outline = new List<Vector2>();
            AddEdgePoints(outline, new Vector2(-h + w, -h), new Vector2(-h, -h)); // bottom edge, east to west
            AddEdgePoints(outline, new Vector2(-h, -h), new Vector2(-h, h));      // left edge
            AddEdgePoints(outline, new Vector2(-h, h), new Vector2(h, h));        // top edge
            AddEdgePoints(outline, new Vector2(h, h), new Vector2(h, h - w));     // right edge, short
            outline.RemoveAt(outline.Count - 1);
            outline.AddRange(shoreTop);
            outline.RemoveAt(outline.Count - 1);
            outline.AddRange(shoreSide);
            outline.RemoveAt(outline.Count - 1);
            builder.AddFan(new Vector2(-h + w * 0.5f, h - w * 0.5f), outline);
            builder.AddBank(shoreTop, _ => Vector2.down);
            builder.AddBank(shoreSide, _ => Vector2.right);
        }

        /// <summary>Quarter disk of radius h + c at a cell corner; startDeg is the direction of its first edge.</summary>
        private void AddConvex(Builder builder, Vector2 corner, float startDeg, int arc)
        {
            float r = _h + Offset;
            List<Vector2> shore = ArcPoints(corner, r, startDeg, startDeg + 90f, arc);
            Vector2 a = shore[0], b = shore[^1];
            var outline = new List<Vector2>();
            AddEdgePoints(outline, b, corner);
            AddEdgePoints(outline, corner, a);
            outline.RemoveAt(outline.Count - 1);
            outline.AddRange(shore);
            outline.RemoveAt(outline.Count - 1);
            Vector2 centroid = corner + ((a - corner) + (b - corner)) * 0.4f;
            builder.AddFan(centroid, outline);
            builder.AddBank(shore, p => (p - corner).normalized);
        }

        /// <summary>
        /// Copy of a coast mesh turned by yawDeg and cut at local z = split, keeping z &lt;= split (keepBelow) or z &gt;= split.
        /// The caller owns the result (spawn it with yaw 0, destroy it on clear).
        /// </summary>
        public static Mesh ClipZ(Mesh source, float yawDeg, float split, bool keepBelow)
        {
            Quaternion turn = Quaternion.Euler(0f, yawDeg, 0f);
            Vector3[] srcVertices = source.vertices;
            Vector3[] srcNormals = source.normals;
            Vector2[] srcUvs = source.uv;
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var poly = new List<int>(6);

            float Side(int i) => keepBelow ? split - vertices[i].z : vertices[i].z - split;
            int Lerp(int a, int b)
            {
                float t = Mathf.Clamp01(Side(a) / (Side(a) - Side(b)));
                Vector3 p = Vector3.Lerp(vertices[a], vertices[b], t);
                p.z = split;
                vertices.Add(p);
                normals.Add(Vector3.Lerp(normals[a], normals[b], t).normalized);
                uvs.Add(Vector2.Lerp(uvs[a], uvs[b], t));
                return vertices.Count - 1;
            }

            for (int i = 0; i < srcVertices.Length; i++)
            {
                vertices.Add(turn * srcVertices[i]);
                normals.Add(turn * srcNormals[i]);
                uvs.Add(srcUvs[i]);
            }

            var submeshes = new List<int>[source.subMeshCount];
            for (int s = 0; s < source.subMeshCount; s++)
            {
                var output = new List<int>();
                int[] tris = source.GetTriangles(s);
                for (int t = 0; t < tris.Length; t += 3)
                {
                    // Sutherland-Hodgman against one plane; winding is kept.
                    poly.Clear();
                    for (int k = 0; k < 3; k++)
                    {
                        int a = tris[t + k], b = tris[t + (k + 1) % 3];
                        bool aIn = Side(a) >= 0f, bIn = Side(b) >= 0f;
                        if (aIn) poly.Add(a);
                        if (aIn != bIn) poly.Add(Lerp(a, b));
                    }
                    for (int k = 1; k + 1 < poly.Count; k++)
                        output.AddRange(new[] { poly[0], poly[k], poly[k + 1] });
                }
                submeshes[s] = output;
            }

            var mesh = new Mesh { name = $"{source.name}_Clip", indexFormat = vertices.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.subMeshCount = submeshes.Length;
            for (int s = 0; s < submeshes.Length; s++) mesh.SetTriangles(submeshes[s], s);
            mesh.RecalculateBounds();
            if (!Application.isPlaying) mesh.hideFlags = HideFlags.DontSave;
            Physics.BakeMesh(mesh.GetEntityId(), false);
            return mesh;
        }

        private static List<Vector2> ArcPoints(Vector2 center, float radius, float fromDeg, float toDeg, int segments)
        {
            var points = new List<Vector2>(segments + 1);
            for (int i = 0; i <= segments; i++)
            {
                float a = Mathf.Lerp(fromDeg, toDeg, (float)i / segments) * Mathf.Deg2Rad;
                points.Add(center + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * radius);
            }
            return points;
        }

        /// <summary>Points from a to b along a cell edge, including every ground-grid vertex between them; both ends included.</summary>
        private void AddEdgePoints(List<Vector2> points, Vector2 a, Vector2 b)
        {
            float step = _h * 2f / EdgeSubdivisions;
            Vector2 dir = b - a;
            float length = dir.magnitude;
            dir /= length;
            bool alongX = Mathf.Abs(dir.x) > 0.5f;
            float from = alongX ? a.x : a.y, to = alongX ? b.x : b.y;

            if (points.Count == 0 || (points[^1] - a).sqrMagnitude > 1e-6f) points.Add(a);
            var grid = new List<float>();
            for (int i = 0; i <= EdgeSubdivisions; i++)
            {
                float g = -_h + i * step;
                if (g > Mathf.Min(from, to) + 0.01f && g < Mathf.Max(from, to) - 0.01f) grid.Add(g);
            }
            if (to < from) grid.Reverse();
            foreach (float g in grid) points.Add(alongX ? new Vector2(g, a.y) : new Vector2(a.x, g));
            points.Add(b);
        }

        private float BankRun() => _settings.BankWidth * (_settings.LakeDepth + BankSkirt) / Mathf.Max(0.01f, _settings.LakeDepth);

        private sealed class Builder
        {
            private readonly float _drop;
            private readonly float _run;
            private readonly List<Vector3> _vertices = new();
            private readonly List<Vector3> _normals = new();
            private readonly List<Vector2> _uvs = new();
            private readonly List<int> _land = new();
            private readonly List<int> _bank = new();

            public Builder(float drop, float run)
            {
                _drop = drop;
                _run = run;
            }

            public void AddFan(Vector2 center, List<Vector2> outline)
            {
                int c = Add(new Vector3(center.x, 0f, center.y), Vector3.up);
                int first = _vertices.Count;
                foreach (Vector2 p in outline) Add(new Vector3(p.x, 0f, p.y), Vector3.up);
                for (int i = 0; i < outline.Count; i++)
                    AddUpTriangle(_land, c, first + i, first + (i + 1) % outline.Count);
            }

            /// <summary>Flat land between two polylines of equal length.</summary>
            public void AddStrip(List<Vector2> a, List<Vector2> b)
            {
                int first = _vertices.Count;
                for (int i = 0; i < a.Count; i++)
                {
                    Add(new Vector3(a[i].x, 0f, a[i].y), Vector3.up);
                    Add(new Vector3(b[i].x, 0f, b[i].y), Vector3.up);
                }
                for (int i = 0; i < a.Count - 1; i++)
                {
                    int p = first + i * 2;
                    AddUpTriangle(_land, p, p + 2, p + 3);
                    AddUpTriangle(_land, p, p + 3, p + 1);
                }
            }

            /// <summary>Strip from the shore line at y 0 down to under the ice, outward along lakeward(p).</summary>
            public void AddBank(List<Vector2> shore, Func<Vector2, Vector2> lakeward)
            {
                int first = _vertices.Count;
                foreach (Vector2 p in shore)
                {
                    Vector2 d = lakeward(p);
                    Vector2 q = p + d * _run;
                    Vector3 normal = new Vector3(d.x * _drop, _run, d.y * _drop).normalized;
                    Add(new Vector3(p.x, 0f, p.y), normal);
                    Add(new Vector3(q.x, -_drop, q.y), normal);
                }
                for (int i = 0; i < shore.Count - 1; i++)
                {
                    int a = first + i * 2, b = a + 1, c = a + 2, d = a + 3;
                    AddUpTriangle(_bank, a, c, d);
                    AddUpTriangle(_bank, a, d, b);
                }
            }

            private int Add(Vector3 position, Vector3 normal)
            {
                _vertices.Add(position);
                _normals.Add(normal);
                _uvs.Add(new Vector2(position.x, position.z) / UvMeters);
                return _vertices.Count - 1;
            }

            /// <summary>Unity front faces are clockwise seen from the normal; every shore face looks up.</summary>
            private void AddUpTriangle(List<int> target, int a, int b, int c)
            {
                Vector3 n = Vector3.Cross(_vertices[b] - _vertices[a], _vertices[c] - _vertices[a]);
                if (n.sqrMagnitude < 1e-8f) return;
                if (n.y >= 0f) target.AddRange(new[] { a, b, c });
                else target.AddRange(new[] { a, c, b });
            }

            public Mesh ToMesh(string name)
            {
                var mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt16 };
                mesh.SetVertices(_vertices);
                mesh.SetNormals(_normals);
                mesh.SetUVs(0, _uvs);
                mesh.subMeshCount = 2;
                mesh.SetTriangles(_land, 0);
                mesh.SetTriangles(_bank, 1);
                mesh.RecalculateBounds();
                if (!Application.isPlaying) mesh.hideFlags = HideFlags.DontSave;
                Physics.BakeMesh(mesh.GetEntityId(), false);
                return mesh;
            }
        }
    }
}
