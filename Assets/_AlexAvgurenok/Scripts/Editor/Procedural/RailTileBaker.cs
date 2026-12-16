using System.Collections.Generic;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using WSMGameStudio.Splines;

/// <summary>
/// Bakes railroad tile templates for RailroadGenerator. Rerunning overwrites everything
/// (idempotent); asset GUIDs are kept.
///
/// Each tile: a WSM Spline along the track + a rail mesh bent along it from the Railroad Builder
/// segment (1.2 m sleeper + rails). Ground is not part of a rail tile: RailroadGenerator lays ground
/// and shore tiles per cell from the coast mask (the GroundTile prefab baked here is the full-land tile).
///
/// For the Web build:
///   - the rail mesh is cut into ~25 m chunks, each with its own LODGroup (LOD0 = full segment,
///     LOD1 = simplified, then culled) so chunks behind the camera and in fog are not drawn;
///   - vertices carry only position/normal/UV, no tangents or colors (PSX Lit does not read them
///     for rails); meshes are not CPU-readable (no copy kept in memory);
///   - rails cast no shadows: invisible in a flat world, and a shadowed light is expensive;
///   - no MeshColliders at all: the train needs none (it follows the spline), the player
///     walks on the tile ground.
/// All three tile kinds share the same meshes across instances, one copy in memory.
/// </summary>
public static class RailTileBaker
{
    private const string OutDir = "Assets/_AlexAvgurenok/Procedural/Railroad";
    private const string SegmentLod0Path = "Assets/WSM Game Studio/Train Controller_v3/Railroad Builder/Models/RailsSegment_LOD0.fbx";
    private const string SegmentLod1Path = "Assets/WSM Game Studio/Train Controller_v3/Railroad Builder/Models/RailsSegment_LOD2.fbx";
    private const string RailMaterialPath = "Assets/WSM Game Studio/Train Controller_v3/Railroad Builder/Models/Materials/Rails.mat";

    private const float TileSize = 200f;
    private const float ChunkLength = 25f;
    private const int GroundSubdivisions = 8;
    // LOD thresholds are by distance: converted to screen height for the player camera FOV
    // (vertical ~63 = Player.prefab _walkFOV 95 horizontal at 16:9; 60 kept, LODs switch ~5% early) and Web quality lodBias (1). Beyond ~150 m fog eats
    // everything, and at 360p the rails are just flickering pixels.
    private const float LodReferenceFov = 60f;
    private const float Lod0MaxDistance = 35f;   // full segment
    private const float Lod1MaxDistance = 80f;   // simplified segment
    private const float Lod2MaxDistance = 160f;  // flat image ribbon, nothing beyond
    private const float FarRibbonStep = 5f;
    private const float FarRibbonWidth = 3f;     // sleeper width
    private const float FarRibbonHeight = 0.1f;  // above ground: no z-fighting at 150 m
    // Cubic Bezier quarter circle: handle length = R * 4/3 * tan(pi/8).
    private const float QuarterArcHandle = 0.5522847f;

    private sealed class Lut
    {
        public readonly List<Vector3> Points = new();
        public readonly List<float> Lengths = new();
        public float Total => Lengths[^1];

        public void Sample(float s, out Vector3 position, out Vector3 tangent)
        {
            s = Mathf.Clamp(s, 0f, Total);
            int lo = 0, hi = Lengths.Count - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (Lengths[mid] <= s) lo = mid; else hi = mid;
            }
            float span = Mathf.Max(Lengths[hi] - Lengths[lo], 1e-6f);
            position = Vector3.Lerp(Points[lo], Points[hi], (s - Lengths[lo]) / span);
            tangent = (Points[hi] - Points[lo]).normalized;
        }
    }

    [MenuItem("IRON MAW/Railroad/Bake Rail Tiles")]
    public static void Bake()
    {
        EnsureFolder(OutDir);

        Mesh lod0 = LoadMesh(SegmentLod0Path);
        Mesh lod1 = LoadMesh(SegmentLod1Path);
        Material vendorRailMaterial = AssetDatabase.LoadAssetAtPath<Material>(RailMaterialPath);
        Material railMaterial = GetOrCreateRailMaterial(vendorRailMaterial);
        Material groundMaterial = GetOrCreateGroundMaterial(vendorRailMaterial);
        Material farMaterial = GetOrCreateFarRailMaterial(groundMaterial, lod0);

        float railTop = lod0.bounds.max.y;
        Mesh groundMesh = SaveMesh(BuildGroundMesh(), $"{OutDir}/Mesh_Ground.asset");

        GameObject groundPrefab = SaveGroundPrefab(groundMesh, groundMaterial);
        RailTile straight = BakeTile(RailTileKind.Straight, lod0, lod1, railMaterial, farMaterial);
        RailTile left = BakeTile(RailTileKind.TurnLeft, lod0, lod1, railMaterial, farMaterial);
        RailTile right = BakeTile(RailTileKind.TurnRight, lod0, lod1, railMaterial, farMaterial);

        string setPath = "Assets/_AlexAvgurenok/Settings/Procedural/RailTileSet.asset";
        var set = AssetDatabase.LoadAssetAtPath<RailTileSetSO>(setPath);
        if (set == null)
        {
            set = ScriptableObject.CreateInstance<RailTileSetSO>();
            AssetDatabase.CreateAsset(set, setPath);
        }
        set.EditorSetup(TileSize, railTop, straight, left, right, groundPrefab);
        EditorUtility.SetDirty(set);

        AssetDatabase.SaveAssets();
        Debug.Log($"[RailTileBaker] Baked tiles into {OutDir} (tile {TileSize} m, rail top {railTop:F3} m, " +
                  $"segment LOD0 {lod0.vertexCount}v / LOD1 {lod1.vertexCount}v).");
    }

    private static RailTile BakeTile(RailTileKind kind, Mesh lod0, Mesh lod1, Material railMaterial, Material farMaterial)
    {
        var root = new GameObject($"RailTile_{kind}");
        try
        {
            var centerlineGo = new GameObject("Centerline");
            centerlineGo.transform.SetParent(root.transform, false);
            Spline spline = centerlineGo.AddComponent<Spline>();
            ConfigureSpline(spline, kind);

            Lut lut = BuildLut(spline);
            string meshPath = $"{OutDir}/Mesh_RailTile_{kind}.asset";
            List<Mesh> meshes = BuildRailChunks(kind, lut, lod0, lod1, out List<(Vector3 pivot, int lod0Index, int lod1Index, int lod2Index)> chunks);
            SaveMeshBundle(meshes, meshPath);

            var rails = new GameObject("Rails");
            rails.transform.SetParent(root.transform, false);
            for (int i = 0; i < chunks.Count; i++)
                AddChunk(rails.transform, $"Chunk_{i:00}", chunks[i].pivot, meshes[chunks[i].lod0Index], meshes[chunks[i].lod1Index],
                    meshes[chunks[i].lod2Index], railMaterial, farMaterial);


            RailTile tile = root.AddComponent<RailTile>();
            tile.EditorSetup(kind, spline);

            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, $"{OutDir}/RailTile_{kind}.prefab");
            return prefab.GetComponent<RailTile>();
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }

    private static void ConfigureSpline(Spline spline, RailTileKind kind)
    {
        float h = TileSize * 0.5f;
        float k = h * QuarterArcHandle;
        float side = kind == RailTileKind.TurnRight ? 1f : -1f;

        Vector3[] points = kind == RailTileKind.Straight
            ? new[] { new Vector3(0, 0, -h), new Vector3(0, 0, -h / 3f), new Vector3(0, 0, h / 3f), new Vector3(0, 0, h) }
            : new[] { new Vector3(0, 0, -h), new Vector3(0, 0, -h + k), new Vector3(side * (h - k), 0, 0), new Vector3(side * h, 0, 0) };

        spline.ControlPointsPositions = points;
        spline.ControlPointsRotations = new[] { Quaternion.identity, Quaternion.identity, Quaternion.identity, Quaternion.identity };
        spline.Modes = new[] { BezierHandlesAlignment.Free, BezierHandlesAlignment.Free };
        spline.ControlPointsNormals = new[] { Vector3.up, Vector3.up };
        spline.FollowTerrain = false;
    }

    private static Lut BuildLut(Spline spline)
    {
        const int samples = 4096;
        var lut = new Lut();
        float length = 0f;
        Vector3 previous = spline.GetPoint(0f);
        lut.Points.Add(previous);
        lut.Lengths.Add(0f);
        for (int i = 1; i <= samples; i++)
        {
            Vector3 p = spline.GetPoint((float)i / samples);
            length += Vector3.Distance(previous, p);
            lut.Points.Add(p);
            lut.Lengths.Add(length);
            previous = p;
        }
        return lut;
    }

    private static List<Mesh> BuildRailChunks(RailTileKind kind, Lut lut, Mesh lod0, Mesh lod1,
        out List<(Vector3 pivot, int lod0Index, int lod1Index, int lod2Index)> chunks)
    {
        float segmentLength = lod0.bounds.size.z;
        int segments = Mathf.Max(1, Mathf.RoundToInt(lut.Total / segmentLength));
        float scaledSegment = lut.Total / segments;
        int chunkCount = Mathf.Max(1, Mathf.RoundToInt(lut.Total / ChunkLength));

        var meshes = new List<Mesh>();
        chunks = new List<(Vector3, int, int, int)>();

        for (int c = 0; c < chunkCount; c++)
        {
            int first = segments * c / chunkCount;
            int last = segments * (c + 1) / chunkCount; // exclusive
            float midS = (first + last) * 0.5f * scaledSegment;
            lut.Sample(midS, out Vector3 pivot, out _);

            meshes.Add(DeformSegments(lod0, lut, first, last, scaledSegment, pivot, $"{kind}_C{c:00}_LOD0"));
            meshes.Add(DeformSegments(lod1, lut, first, last, scaledSegment, pivot, $"{kind}_C{c:00}_LOD1"));
            meshes.Add(BuildFarRibbon(lut, first * scaledSegment, last * scaledSegment, scaledSegment, pivot, $"{kind}_C{c:00}_LOD2"));
            chunks.Add((pivot, meshes.Count - 3, meshes.Count - 2, meshes.Count - 1));
        }
        return meshes;
    }

    /// <summary>Bends segments [first, last) along the spline. Segment local Z maps to track length.</summary>
    private static Mesh DeformSegments(Mesh segment, Lut lut, int first, int last, float scaledSegment, Vector3 pivot, string name)
    {
        Vector3[] srcVerts = segment.vertices;
        Vector3[] srcNormals = segment.normals;
        Vector2[] srcUv = segment.uv;
        int[] srcTris = segment.triangles;
        float zMin = segment.bounds.min.z;
        float zScale = scaledSegment / segment.bounds.size.z;

        int count = last - first;
        var vertices = new List<Vector3>(srcVerts.Length * count);
        var normals = new List<Vector3>(srcVerts.Length * count);
        var uvs = new List<Vector2>(srcVerts.Length * count);
        var triangles = new List<int>(srcTris.Length * count);

        // Segment waste: sleeper bottoms and rail feet face the ground and are never visible
        // (~20% of LOD0 triangles). Drop them and any vertices left without faces.
        var keptTris = new List<int>(srcTris.Length);
        for (int t = 0; t < srcTris.Length; t += 3)
        {
            Vector3 a = srcVerts[srcTris[t]], b = srcVerts[srcTris[t + 1]], c = srcVerts[srcTris[t + 2]];
            if (Vector3.Cross(b - a, c - a).normalized.y < -0.5f) continue;
            keptTris.Add(srcTris[t]); keptTris.Add(srcTris[t + 1]); keptTris.Add(srcTris[t + 2]);
        }
        var remap = new Dictionary<int, int>();
        var keptVerts = new List<int>();
        foreach (int index in keptTris)
            if (!remap.ContainsKey(index)) { remap[index] = keptVerts.Count; keptVerts.Add(index); }

        for (int s = first; s < last; s++)
        {
            int baseIndex = vertices.Count;
            float s0 = s * scaledSegment;
            foreach (int v in keptVerts)
            {
                Vector3 local = srcVerts[v];
                lut.Sample(s0 + (local.z - zMin) * zScale, out Vector3 position, out Vector3 tangent);
                Vector3 right = Vector3.Cross(Vector3.up, tangent).normalized;
                Vector3 up = Vector3.Cross(tangent, right);

                vertices.Add(position + right * local.x + up * local.y - pivot);
                Vector3 n = srcNormals[v];
                normals.Add((right * n.x + up * n.y + tangent * n.z).normalized);
                uvs.Add(srcUv[v]);
            }
            foreach (int index in keptTris) triangles.Add(baseIndex + remap[index]);
        }

        var mesh = new Mesh { name = name, indexFormat = vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
        mesh.SetVertices(vertices);
        mesh.SetNormals(normals);
        mesh.SetUVs(0, uvs);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateBounds();
        mesh.Optimize();
        CompressVertices(mesh);
        return mesh;
    }

    /// <summary>
    /// Position Float32 (25 m chunks need the precision), normal SNorm8, UV Float16:
    /// 32 -> 20 bytes per vertex, smaller build and VRAM.
    /// </summary>
    private static void CompressVertices(Mesh mesh)
    {
        mesh.SetVertexBufferParams(mesh.vertexCount,
            new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
            new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.SNorm8, 4),
            new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float16, 2));
    }

    /// <summary>
    /// Far LOD: a flat ribbon as wide as a sleeper, ~5 m steps, 2 triangles per step instead of
    /// ~90 for segments. The top view is drawn in a tiny texture (see GetOrCreateFarRailMaterial);
    /// V = track length in sleeper periods, so the pattern lines up with the real sleepers.
    /// </summary>
    private static Mesh BuildFarRibbon(Lut lut, float s0, float s1, float sleeperPeriod, Vector3 pivot, string name)
    {
        int steps = Mathf.Max(1, Mathf.RoundToInt((s1 - s0) / FarRibbonStep));
        var vertices = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var triangles = new List<int>();
        float h = FarRibbonWidth * 0.5f;

        for (int i = 0; i <= steps; i++)
        {
            float s = Mathf.Lerp(s0, s1, (float)i / steps);
            lut.Sample(s, out Vector3 position, out Vector3 tangent);
            Vector3 right = Vector3.Cross(Vector3.up, tangent).normalized;
            Vector3 center = position + Vector3.up * FarRibbonHeight - pivot;
            vertices.Add(center - right * h);
            vertices.Add(center + right * h);
            normals.Add(Vector3.up);
            normals.Add(Vector3.up);
            float v = s / sleeperPeriod;
            uvs.Add(new Vector2(0f, v));
            uvs.Add(new Vector2(1f, v));
            if (i == 0) continue;
            int b = i * 2;
            triangles.AddRange(new[] { b - 2, b, b - 1, b - 1, b, b + 1 });
        }

        var mesh = new Mesh { name = name };
        mesh.SetVertices(vertices);
        mesh.SetNormals(normals);
        mesh.SetUVs(0, uvs);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateBounds();
        CompressVertices(mesh);
        return mesh;
    }

    private static void AddChunk(Transform parent, string name, Vector3 pivot, Mesh lod0, Mesh lod1, Mesh lod2,
        Material material, Material farMaterial)
    {
        var chunk = new GameObject(name);
        chunk.transform.SetParent(parent, false);
        chunk.transform.localPosition = pivot;

        Renderer r0 = AddRenderer(chunk.transform, "LOD0", lod0, material);
        Renderer r1 = AddRenderer(chunk.transform, "LOD1", lod1, material);
        Renderer r2 = AddRenderer(chunk.transform, "LOD2", lod2, farMaterial);

        LODGroup group = chunk.AddComponent<LODGroup>();
        group.SetLODs(new[]
        {
            new LOD(0.5f, new[] { r0 }),
            new LOD(0.2f, new[] { r1 }),
            new LOD(0.1f, new[] { r2 }),
        });
        group.RecalculateBounds();
        // Past the last threshold is LOD Culled: the chunk is not drawn at all.
        LOD[] lods = group.GetLODs();
        lods[0].screenRelativeTransitionHeight = ScreenHeightAt(group.size, Lod0MaxDistance);
        lods[1].screenRelativeTransitionHeight = ScreenHeightAt(group.size, Lod1MaxDistance);
        lods[2].screenRelativeTransitionHeight = ScreenHeightAt(group.size, Lod2MaxDistance);
        group.SetLODs(lods);
    }

    /// <summary>Fraction of screen height a group of the given size covers at the given distance.</summary>
    private static float ScreenHeightAt(float size, float distance) =>
        size / (2f * distance * Mathf.Tan(LodReferenceFov * 0.5f * Mathf.Deg2Rad));

    private static Renderer AddRenderer(Transform parent, string name, Mesh mesh, Material material)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = go.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.lightProbeUsage = LightProbeUsage.Off;
        renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        return renderer;
    }

    private static Mesh BuildGroundMesh()
    {
        int n = GroundSubdivisions;
        float h = TileSize * 0.5f;
        var vertices = new List<Vector3>();
        var uvs = new List<Vector2>();
        var normals = new List<Vector3>();
        var triangles = new List<int>();

        for (int z = 0; z <= n; z++)
            for (int x = 0; x <= n; x++)
            {
                var p = new Vector3(-h + TileSize * x / n, 0f, -h + TileSize * z / n);
                vertices.Add(p);
                normals.Add(Vector3.up);
                uvs.Add(new Vector2(p.x, p.z) / 8f);
            }

        for (int z = 0; z < n; z++)
            for (int x = 0; x < n; x++)
            {
                int i = z * (n + 1) + x;
                triangles.AddRange(new[] { i, i + n + 1, i + 1, i + 1, i + n + 1, i + n + 2 });
            }

        var mesh = new Mesh { name = "Ground" };
        mesh.SetVertices(vertices);
        mesh.SetNormals(normals);
        mesh.SetUVs(0, uvs);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    private static void AddGround(Transform parent, Mesh mesh, Material material)
    {
        var ground = new GameObject("Ground");
        ground.transform.SetParent(parent, false);
        ground.AddComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = ground.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.lightProbeUsage = LightProbeUsage.Off;
        renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;

        // One box per tile: the player has somewhere to jump down to, and it is nearly free for physics.
        BoxCollider box = ground.AddComponent<BoxCollider>();
        box.center = new Vector3(0f, -0.5f, 0f);
        box.size = new Vector3(TileSize, 1f, TileSize);
        ground.isStatic = false;
    }

    private static GameObject SaveGroundPrefab(Mesh mesh, Material material)
    {
        var root = new GameObject("GroundTile");
        try
        {
            AddGround(root.transform, mesh, material);
            return PrefabUtility.SaveAsPrefabAsset(root, $"{OutDir}/GroundTile.prefab");
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }

    /// <summary>
    /// Own copy of the rail material (vendor Rails.mat is left untouched). No normal map:
    /// baked meshes have no tangents (the shader would get a garbage basis on curves), and on
    /// PSX rails with a 32x32 albedo it is invisible anyway, saving a sample, an interpolator and a texture.
    /// </summary>
    private static Material GetOrCreateRailMaterial(Material template)
    {
        string path = $"{OutDir}/M_Rails.mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material != null) return material;

        material = new Material(template) { name = "M_Rails" };
        material.SetTexture("_BumpMap", null);
        material.SetFloat("_UseNormalMap", 0f);
        material.DisableKeyword("_NORMALMAP");
        AssetDatabase.CreateAsset(material, path);
        return material;
    }

    /// <summary>
    /// Far ribbon material: PSX Lit like the ground (same lighting, so the ribbon background blends with snow)
    /// + a 16x8 texture of one sleeper period seen from above: sleeper + two rails. Trilinear mipmaps
    /// average the stripes into an even dark ribbon at distance instead of flickering.
    /// </summary>
    private static Material GetOrCreateFarRailMaterial(Material groundMaterial, Mesh segment)
    {
        const int w = 16, h = 8;
        string texPath = $"{OutDir}/T_RailsFar.asset";
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, true)
        {
            name = "T_RailsFar",
            wrapModeU = TextureWrapMode.Clamp,
            wrapModeV = TextureWrapMode.Repeat,
            filterMode = FilterMode.Trilinear,
        };

        // Track gauge from the topmost segment vertices (rail heads).
        float top = segment.bounds.max.y, gauge = 0f;
        int n = 0;
        foreach (Vector3 v in segment.vertices)
            if (v.y > top - 0.01f) { gauge += Mathf.Abs(v.x); n++; }
        gauge = n > 0 ? gauge / n : 0.75f;
        int railPx0 = Mathf.Clamp(Mathf.RoundToInt((0.5f - gauge / FarRibbonWidth) * w), 0, w / 2 - 1);
        int railPx1 = w - 1 - railPx0;

        Color ground = groundMaterial.GetColor("_BaseColor");
        var sleeper = new Color(0.20f, 0.18f, 0.16f);
        var rail = new Color(0.12f, 0.12f, 0.13f);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                Color c = y < 2 ? sleeper : ground; // sleeper ~0.3 m of a 1.2 m period
                if (x == railPx0 || x == railPx1) c = rail;
                tex.SetPixel(x, y, c);
            }
        tex.Apply(true, true);
        if (AssetDatabase.LoadMainAssetAtPath(texPath) != null) AssetDatabase.DeleteAsset(texPath);
        AssetDatabase.CreateAsset(tex, texPath);

        string path = $"{OutDir}/M_RailsFar.mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material == null)
        {
            material = new Material(groundMaterial) { name = "M_RailsFar" };
            AssetDatabase.CreateAsset(material, path);
        }
        material.SetTexture("_BaseMap", tex);
        material.SetColor("_BaseColor", Color.white);
        material.SetFloat("_AffineStrength", 0f); // ribbon at grazing angles; affine mapping would tear it
        EditorUtility.SetDirty(material);
        return material;
    }

    private static Material GetOrCreateGroundMaterial(Material template)
    {
        string path = $"{OutDir}/M_RailGround.mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material != null) return material;

        material = new Material(template) { name = "M_RailGround" };
        material.SetTexture("_BaseMap", null);
        material.SetColor("_BaseColor", new Color(0.78f, 0.80f, 0.84f));
        // Large flat triangles: Gouraud lies here, so light per pixel (PSX Lit, Pixel).
        material.SetFloat("_PSXLighting", 1f);
        material.DisableKeyword("_PSXLIGHTING_VERTEX");
        material.EnableKeyword("_PSXLIGHTING_PIXEL");
        // Without a texture, snap/dither/light noise draw ripples on the plane; the ground needs none.
        material.SetFloat("_LightTexelSnap", 0f);
        material.SetFloat("_LightDither", 0f);
        material.SetFloat("_LightNoise", 0f);
        // Template is the rail material: its normal map stretched over a ground tile drew ragged
        // stripes. The ground mesh also has no tangents. Shadow texel snapping is meaningless without
        // a Base Map too (one cell = the whole face).
        material.SetTexture("_BumpMap", null);
        material.SetFloat("_UseNormalMap", 0f);
        material.DisableKeyword("_NORMALMAP");
        material.SetFloat("_ShadowTexelSnap", 0f);
        AssetDatabase.CreateAsset(material, path);
        return material;
    }

    private static Mesh LoadMesh(string fbxPath)
    {
        foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(fbxPath))
            if (o is Mesh m) return m;
        throw new System.InvalidOperationException($"[RailTileBaker] No mesh in {fbxPath}");
    }

    private static Mesh SaveMesh(Mesh mesh, string path)
    {
        SaveMeshBundle(new List<Mesh> { mesh }, path);
        return AssetDatabase.LoadAssetAtPath<Mesh>(path);
    }

    /// <summary>
    /// All tile meshes go in one .asset (first is the main asset, the rest sub-assets). An existing
    /// file is overwritten in place so GUIDs and prefab references survive.
    /// </summary>
    private static void SaveMeshBundle(List<Mesh> meshes, string path)
    {
        foreach (Mesh m in meshes) MakeGpuOnly(m);

        if (AssetDatabase.LoadMainAssetAtPath(path) != null)
            AssetDatabase.DeleteAsset(path);

        AssetDatabase.CreateAsset(meshes[0], path);
        for (int i = 1; i < meshes.Count; i++)
            AssetDatabase.AddObjectToAsset(meshes[i], path);
        AssetDatabase.ImportAsset(path);
    }

    private static void MakeGpuOnly(Mesh mesh)
    {
        var so = new SerializedObject(mesh);
        SerializedProperty readable = so.FindProperty("m_IsReadable");
        if (readable != null)
        {
            readable.boolValue = false;
            so.ApplyModifiedPropertiesWithoutUndo();
        }
    }

    private static void EnsureFolder(string path)
    {
        string[] parts = path.Split('/');
        string current = parts[0];
        for (int i = 1; i < parts.Length; i++)
        {
            string next = $"{current}/{parts[i]}";
            if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(current, parts[i]);
            current = next;
        }
    }
}
