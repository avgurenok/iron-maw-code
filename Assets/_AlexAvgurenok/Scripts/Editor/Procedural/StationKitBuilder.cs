using System;
using Unity.Scripting.LifecycleManagement;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Avgurenok.Editor;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// IRON MAW/Stations/Rebuild Station Kit: from the v2 kit FBX and station_kit_manifest.json builds
///   1. missing IM_* materials (PSX Lit, color/emission from NEW_MATS in station_kit_v2.py);
///   2. FBX import settings (Y-up as is, scale 1, material remap by name);
///   3. a prefab variant per module with colliders per the rules below;
///   4. StationKitSO with the module list, sockets and decor spots.
/// Idempotent: rerunning overwrites prefabs in place (GUIDs are kept).
///
/// Colliders:
///   - hall shell, gates, tunnels: MeshCollider (light meshes, all static);
///   - facades: MeshCollider only on plinths (Base*, CornerBase, Return_Base); the player never gets
///     above 32 m, and StationBuilder's invisible slabs stop climbing on top;
///   - decor and exterior towers: MeshCollider (exact shape, all static): a bounding box per mesh turned the
///     signal arm, the mushroom column cap and the loudspeaker heads into invisible walls;
///   - gate leaves: BoxCollider (they move); fan rotor, clock hands, altar counter drums and decals (*_Decals) get no collider;
///   - anything entirely above 13 m (player eye height never goes higher) gets no collider.
/// Footstep surfaces come from the IM_* materials (GroundSurfaceMaterials asset), not from tags.
/// Materials named "*-interior" are copies of their base without snow (snow only on the outer facades).
/// Slots listed in KitMaterialMerge are remapped to their canonical material and never get a .mat of their own.
/// </summary>
[NoAutoStaticsCleanup]
public static class StationKitBuilder
{
    private const string ModelFolder = "Assets/_AlexAvgurenok/Models/Station/Kit_v2";
    private const string ManifestPath = ModelFolder + "/station_kit_manifest.json";
    private const string MaterialFolder = "Assets/_AlexAvgurenok/Materials&Textures/_station";
    private const string MaterialFallbackFolder = "Assets/_AlexAvgurenok/Materials&Textures/_LOCOMOTIVE_Cowcatcher";
    private const string MaterialTemplate = MaterialFolder + "/IM_walls.mat";
    private const string OutputFolder = "Assets/_AlexAvgurenok/Procedural/Stations";
    private const string PrefabFolder = OutputFolder + "/Modules";
    private const string KitPath = "Assets/_AlexAvgurenok/Settings/Procedural/StationKit.asset";
    private const float UnreachableAboveY = 13f;
    private const string InteriorSuffix = "-interior";
    private const float ClockMinuteDegreesPerSecond = -3f;   // negative = counter-clockwise seen from the front
    private const float ClockHourDegreesPerSecond = -0.25f;
    private const string AltarDigitsMaterial = "IM_AltarDigits";
    private const string AltarDigitsSource = "IM_OdometerDigits";
    private const float AltarDigitsGlow = 1.2f;   // ALTAR_DIGIT_GLOW in station_kit_v2.py
    private const string AltarDigitsTexture = "Assets/_AlexAvgurenok/Materials&Textures/AltarDrum/Textures/T_AltarDrumGlyphs.png"; // 0-9, +, -

    // name -> (base color, emission strength), a copy of NEW_MATS from station_kit_v2.py.
    // Slots merged into another material (KitMaterialMerge: IM_Wood, IM_Clockface, IM_Sign, IM_Coal) have no recipe.
    private static readonly Dictionary<string, (Color Color, float Emission)> NewMaterials = new()
    {
        ["IM_Brass"] = (new Color(0.55f, 0.42f, 0.18f), 0f),
        ["IM_Lamp"] = (new Color(1.0f, 0.78f, 0.42f), 4f),
        ["IM_LampRed"] = (new Color(0.9f, 0.08f, 0.04f), 3f),
        ["IM_Window_Lit"] = (new Color(1.0f, 0.62f, 0.25f), 2.5f),
        ["IM_Fabric"] = (new Color(0.12f, 0.11f, 0.12f), 0f),
        ["IM_Screen"] = (new Color(0.55f, 0.75f, 0.7f), 1.5f),
        ["IM_Paper"] = (new Color(0.72f, 0.66f, 0.5f), 0f),
        ["IM_Mural"] = (new Color(0.3f, 0.22f, 0.38f), 0f),
        ["IM_PlatformEdge"] = (new Color(0.75f, 0.62f, 0.18f), 0f),
        ["IM_Rubber"] = (new Color(0.04f, 0.04f, 0.04f), 0f),
        ["IM_Red"] = (new Color(0.30f, 0.03f, 0.03f), 0f),
        ["IM_Concrete"] = (new Color(0.33f, 0.33f, 0.32f), 0f),
        ["IM_LampCold"] = (new Color(0.82f, 0.90f, 1.0f), 6f),
        ["IM_AltarScreen"] = (new Color(0.05f, 0.09f, 0.07f), 0.4f),   // placeholder CRT glass of the altar display
        ["IM_Enamel"] = (new Color(0.70f, 0.67f, 0.56f), 0f),           // shop clinic cabinet
        ["IM_EnamelGreen"] = (new Color(0.13f, 0.30f, 0.24f), 0f),
    };

    [MenuItem("IRON MAW/Stations/Rebuild Station Kit")]
    public static void Rebuild()
    {
        if (!File.Exists(ManifestPath))
        {
            Debug.LogError($"[{nameof(StationKitBuilder)}] No manifest at {ManifestPath}.");
            return;
        }

        var manifest = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(ManifestPath));
        var modules = ((List<object>)manifest["modules"]).Cast<Dictionary<string, object>>().ToList();

        EnsureFolder(OutputFolder);
        EnsureFolder(PrefabFolder);

        Dictionary<string, Material> materials = EnsureMaterials(modules);
        ConfigureImporters(modules, materials);

        var entries = new List<StationModuleEntry>();
        foreach (Dictionary<string, object> module in modules)
        {
            StationModuleEntry entry = BuildModule(module);
            if (entry != null) entries.Add(entry);
        }

        var kit = AssetDatabase.LoadAssetAtPath<StationKitSO>(KitPath);
        if (kit == null)
        {
            kit = ScriptableObject.CreateInstance<StationKitSO>();
            AssetDatabase.CreateAsset(kit, KitPath);
        }
        kit.EditorSetModules(entries.OrderBy(e => e.Name, StringComparer.Ordinal).ToArray());
        EditorUtility.SetDirty(kit);
        AssetDatabase.SaveAssets();

        Debug.Log($"[{nameof(StationKitBuilder)}] 🏗️ Station kit rebuilt: {entries.Count} modules → {KitPath}", kit);
    }

    [MenuItem("IRON MAW/Stations/Rebuild Station Kit (Shop Modules Only)")]
    public static void RebuildShopModules() => RebuildModules("Shop_");

    /// <summary>
    /// Rebuilds only the manifest modules whose names start with <paramref name="prefix"/> and merges them into the kit.
    /// A full Rebuild reimports every FBX (and dirties their .meta files); this touches only the named ones.
    /// </summary>
    public static void RebuildModules(string prefix)
    {
        if (!File.Exists(ManifestPath))
        {
            Debug.LogError($"[{nameof(StationKitBuilder)}] No manifest at {ManifestPath}.");
            return;
        }
        var manifest = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(ManifestPath));
        var modules = ((List<object>)manifest["modules"]).Cast<Dictionary<string, object>>()
            .Where(m => ((string)m["name"]).StartsWith(prefix, StringComparison.Ordinal)).ToList();
        var kit = AssetDatabase.LoadAssetAtPath<StationKitSO>(KitPath);
        if (modules.Count == 0 || kit == null)
        {
            Debug.LogError($"[{nameof(StationKitBuilder)}] Nothing to rebuild: {modules.Count} '{prefix}*' modules in the manifest, kit {(kit != null ? "found" : "missing")}.");
            return;
        }

        EnsureFolder(PrefabFolder);
        Dictionary<string, Material> materials = EnsureMaterials(modules);
        ConfigureImporters(modules, materials);
        var built = new List<StationModuleEntry>();
        foreach (Dictionary<string, object> module in modules)
        {
            StationModuleEntry entry = BuildModule(module);
            if (entry != null) built.Add(entry);
        }

        var names = new HashSet<string>(built.Select(e => e.Name));
        kit.EditorSetModules(kit.Modules.Where(m => m != null && !names.Contains(m.Name)).Concat(built)
            .OrderBy(e => e.Name, StringComparer.Ordinal).ToArray());
        EditorUtility.SetDirty(kit);
        AssetDatabase.SaveAssets();
        Debug.Log($"[{nameof(StationKitBuilder)}] Rebuilt {built.Count} '{prefix}*' modules into {KitPath}.", kit);
    }

    private static Dictionary<string, Material> EnsureMaterials(List<Dictionary<string, object>> modules)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var module in modules)
            if (module.TryGetValue("materials", out object list))
                foreach (object name in (List<object>)list) names.Add((string)name);
        names.Add("IM_door-steel"); // gate leaves come from Station.blend, not in the manifest

        var template = AssetDatabase.LoadAssetAtPath<Material>(MaterialTemplate);
        var result = new Dictionary<string, Material>();

        foreach (string name in names)
        {
            if (KitMaterialMerge.TryGetCanonical(KitMaterialMerge.Kit.Station, name, out Material canonical))
            {
                result[name] = canonical;
                continue;
            }
            Material mat = AssetDatabase.LoadAssetAtPath<Material>($"{MaterialFolder}/{name}.mat")
                           ?? AssetDatabase.LoadAssetAtPath<Material>($"{MaterialFallbackFolder}/{name}.mat");
            if (mat == null && name == AltarDigitsMaterial)
                mat = CreateGlowingCopy(AltarDigitsSource, name, AltarDigitsGlow);
            if (mat == null && template != null && NewMaterials.TryGetValue(name, out var spec))
                mat = CreateMaterial(template, name, spec.Color, spec.Emission);
            if (mat == null && name.EndsWith(InteriorSuffix, StringComparison.Ordinal))
                mat = CreateInteriorMaterial(name);

            if (mat != null) result[name] = mat;
            else Debug.LogWarning($"[{nameof(StationKitBuilder)}] Material {name} not found and has no recipe — FBX keeps its embedded one.");
        }
        return result;
    }

    private static Material CreateMaterial(Material template, string name, Color color, float emission)
    {
        var mat = new Material(template) { name = name };
        if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", null);
        if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", null);
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
        if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);

        if (emission > 0f)
        {
            mat.EnableKeyword("_EMISSION");
            if (mat.HasProperty("_EmissionEnabled")) mat.SetFloat("_EmissionEnabled", 1f);
            mat.SetColor("_EmissionColor", color * emission);
            mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeIndirectEmission;
        }

        string path = $"{MaterialFolder}/{name}.mat";
        AssetDatabase.CreateAsset(mat, path);
        Debug.Log($"[{nameof(StationKitBuilder)}] Created material {path}");
        return mat;
    }

    /// <summary>
    /// The altar counter's glyphs: the cab odometer's digit material (PSX settings) on the 12-cell altar strip, emission through
    /// the same map, so the cream digits glow faintly and the dark cells stay dark. No light reaches the window.
    /// </summary>
    private static Material CreateGlowingCopy(string sourceName, string name, float strength)
    {
        var source = AssetDatabase.LoadAssetAtPath<Material>($"{MaterialFallbackFolder}/{sourceName}.mat")
                     ?? AssetDatabase.LoadAssetAtPath<Material>($"{MaterialFolder}/{sourceName}.mat");
        if (source == null) return null;

        var mat = new Material(source) { name = name };
        var map = AssetDatabase.LoadAssetAtPath<Texture>(AltarDigitsTexture);
        if (map == null) Debug.LogError($"[{nameof(StationKitBuilder)}] Missing {AltarDigitsTexture}: altar drums lose their sign glyphs.");
        if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", map);
        if (mat.HasProperty("_EmissionMap")) mat.SetTexture("_EmissionMap", map);
        if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", Color.white * strength);
        if (mat.HasProperty("_EmissionEnabled")) mat.SetFloat("_EmissionEnabled", 1f);
        mat.EnableKeyword("_EMISSION");
        mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeIndirectEmission;
        // The counter drums have hand-made UVs and no vertex colors: multiplying by a missing color paints them black.
        if (mat.HasProperty("_UseVertexColor")) mat.SetFloat("_UseVertexColor", 0f);
        mat.DisableKeyword("_VERTEXCOLOR_ON");

        string path = $"{MaterialFolder}/{name}.mat";
        AssetDatabase.CreateAsset(mat, path);
        Debug.Log($"[{nameof(StationKitBuilder)}] Created material {path} (glowing copy of {sourceName})");
        return mat;
    }

    private static Material CreateInteriorMaterial(string name)
    {
        string baseName = name.Substring(0, name.Length - InteriorSuffix.Length);
        var source = AssetDatabase.LoadAssetAtPath<Material>($"{MaterialFolder}/{baseName}.mat");
        if (source == null) return null;

        var mat = new Material(source) { name = name };
        if (mat.HasProperty("_SnowEnabled")) mat.SetFloat("_SnowEnabled", 0f);
        mat.DisableKeyword("_PSX_SNOW");

        string path = $"{MaterialFolder}/{name}.mat";
        AssetDatabase.CreateAsset(mat, path);
        Debug.Log($"[{nameof(StationKitBuilder)}] Created interior material {path} (no snow)");
        return mat;
    }

    private static void ConfigureImporters(List<Dictionary<string, object>> modules, Dictionary<string, Material> materials)
    {
        foreach (var module in modules)
        {
            string path = $"{ModelFolder}/{module["fbx"]}";
            if (AssetImporter.GetAtPath(path) is not ModelImporter importer) continue;

            importer.globalScale = 1f;
            importer.useFileScale = true;
            importer.bakeAxisConversion = false;
            importer.importCameras = false;
            importer.importLights = false;
            importer.importVisibility = false;
            importer.importBlendShapes = false;
            importer.importAnimation = false;
            importer.animationType = ModelImporterAnimationType.None;
            importer.addCollider = false;
            importer.isReadable = true; // needed for MeshCollider on runtime instances
            importer.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
            importer.materialLocation = ModelImporterMaterialLocation.InPrefab;

            foreach (var kv in materials)
                importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), kv.Key), kv.Value);

            importer.SaveAndReimport();
        }
    }

    private static StationModuleEntry BuildModule(Dictionary<string, object> module)
    {
        string name = (string)module["name"];
        string category = (string)module["category"];
        var model = AssetDatabase.LoadAssetAtPath<GameObject>($"{ModelFolder}/{module["fbx"]}");
        if (model == null)
        {
            Debug.LogError($"[{nameof(StationKitBuilder)}] FBX for {name} is missing.");
            return null;
        }

        var instance = (GameObject)PrefabUtility.InstantiatePrefab(model);
        try
        {
            StationModuleCategory cat = ParseCategory(category);
            ConfigureRenderers(instance, cat);
            if (cat != StationModuleCategory.Light) WeldTJunctions(instance, name);
            AddLeafCores(instance);
            AddColliders(instance, name, cat);
            AddSpinners(instance);
            AddAltarCounter(instance);
            EconomySetupBuilder.SetupAltar(instance);
            StationShopSetupBuilder.SetupShopProp(instance);

            string prefabPath = $"{PrefabFolder}/{name}.prefab";
            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(instance, prefabPath);

            return new StationModuleEntry
            {
                Name = name,
                Prefab = prefab,
                Category = cat,
                Sockets = CollectSockets(instance, name),
                Footprint = ParseFootprint(module),
            };
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(instance);
        }
    }

    private static StationModuleCategory ParseCategory(string category) => category switch
    {
        "hall" => StationModuleCategory.Hall,
        "hall_seam" => StationModuleCategory.HallSeam,
        "hall_decor" => StationModuleCategory.HallDecor,
        "gate" => StationModuleCategory.Gate,
        "tunnel" => StationModuleCategory.Tunnel,
        "tunnel_seam" => StationModuleCategory.TunnelSeam,
        "facade" => StationModuleCategory.Facade,
        "facade_corner" => StationModuleCategory.FacadeCorner,
        "facade_return" => StationModuleCategory.FacadeReturn,
        "exterior" => StationModuleCategory.Exterior,
        "light" => StationModuleCategory.Light,
        _ => StationModuleCategory.Decor,
    };

    private static bool IsShell(StationModuleCategory cat) => cat is StationModuleCategory.Hall or StationModuleCategory.HallSeam
        or StationModuleCategory.HallDecor or StationModuleCategory.Gate or StationModuleCategory.Tunnel or StationModuleCategory.TunnelSeam
        or StationModuleCategory.Facade or StationModuleCategory.FacadeCorner or StationModuleCategory.FacadeReturn;

    private static void ConfigureRenderers(GameObject instance, StationModuleCategory cat)
    {
        // Walls are one-sided: without Two Sided the moon would shine into the hall through the vault.
        ShadowCastingMode mode = IsShell(cat) ? ShadowCastingMode.TwoSided : ShadowCastingMode.On;
        foreach (MeshRenderer r in instance.GetComponentsInChildren<MeshRenderer>(true))
        {
            // Decals (<module>_Decals) cast no shadows, else a strip 4 mm off the wall draws its shadow on it.
            r.shadowCastingMode = r.gameObject.name.EndsWith("_Decals", StringComparison.Ordinal) ? ShadowCastingMode.Off : mode;
            r.receiveShadows = true;
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }
    }

    /// <summary>
    /// The kit FBX meshes have T-junctions: a vertex of one polygon lies on the edge of a neighbor that has no such vertex
    /// (jamb vs ceiling, ring vs jamb...). The PSX vertex snap moves the two sides apart by a fraction of a pixel and the
    /// outside shows through as a blue line. Splitting the neighbor at that vertex makes the edge shared again.
    /// </summary>
    private static void WeldTJunctions(GameObject instance, string moduleName)
    {
        foreach (MeshFilter mf in instance.GetComponentsInChildren<MeshFilter>(true))
        {
            Mesh src = mf.sharedMesh;
            string objectName = mf.gameObject.name;
            if (src == null || objectName.EndsWith("_Decals", StringComparison.Ordinal)) continue;

            Mesh fixedMesh = SplitTJunctions(src, out int splits);
            if (fixedMesh == null) continue;
            fixedMesh.name = $"{moduleName}_{objectName}_Welded";
            MeshVertexSlim.Apply(fixedMesh, mf.GetComponent<MeshRenderer>()?.sharedMaterials);
            mf.sharedMesh = SaveMeshAsset(fixedMesh, $"{PrefabFolder}/{fixedMesh.name}.asset");
            Debug.Log($"[{nameof(StationKitBuilder)}] {moduleName}/{objectName}: split {splits} triangles at T-junctions.");
        }
    }

    /// <summary>
    /// Writes a generated mesh to its asset and returns the asset object. An existing asset is overwritten IN PLACE:
    /// delete + create at the same path re-created the object, and the module prefabs saved right after kept a
    /// reference that the editor resolved to null after the reimport (dispensers, coal box and vitrine lost their mesh).
    /// </summary>
    private static Mesh SaveMeshAsset(Mesh mesh, string path)
    {
        var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (existing == null)
        {
            AssetDatabase.DeleteAsset(path); // a non-mesh asset in the way
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }
        string name = existing.name;
        EditorUtility.CopySerialized(mesh, existing);
        existing.name = name;
        EditorUtility.SetDirty(existing);
        UnityEngine.Object.DestroyImmediate(mesh);
        return existing;
    }

    private static Mesh SplitTJunctions(Mesh src, out int splits)
    {
        splits = 0;
        const float onEdge = 1e-3f;
        Vector3[] pos = src.vertices;
        var attrs = new MeshAttrs(src);
        var uniquePoints = new List<Vector3>();
        var seen = new HashSet<Vector3Int>();
        foreach (Vector3 p in pos)
            if (seen.Add(Vector3Int.RoundToInt(p * 1000f))) uniquePoints.Add(p);

        var newTris = new List<int>[src.subMeshCount];
        for (int sub = 0; sub < src.subMeshCount; sub++)
        {
            int[] tri = src.GetTriangles(sub);
            var list = newTris[sub] = new List<int>(tri.Length);
            var poly = new List<int>();
            var inserts = new List<(float t, Vector3 p)>();
            for (int t = 0; t < tri.Length; t += 3)
            {
                poly.Clear();
                for (int e = 0; e < 3; e++)
                {
                    int a = tri[t + e], b = tri[t + (e + 1) % 3];
                    poly.Add(a);
                    Vector3 pa = pos[a], d = pos[b] - pa;
                    float len2 = d.sqrMagnitude;
                    if (len2 < 1e-10f) continue;
                    inserts.Clear();
                    Vector3 lo = Vector3.Min(pa, pos[b]) - Vector3.one * onEdge, hi = Vector3.Max(pa, pos[b]) + Vector3.one * onEdge;
                    foreach (Vector3 u in uniquePoints)
                    {
                        if (u.x < lo.x || u.x > hi.x || u.y < lo.y || u.y > hi.y || u.z < lo.z || u.z > hi.z) continue;
                        float k = Vector3.Dot(u - pa, d) / len2;
                        if (k <= onEdge || k >= 1f - onEdge) continue;
                        if ((pa + d * k - u).sqrMagnitude > onEdge * onEdge) continue;
                        inserts.Add((k, u));
                    }
                    inserts.Sort((x, y) => x.t.CompareTo(y.t));
                    foreach (var (k, u) in inserts) poly.Add(attrs.Lerp(a, b, k, u));
                }

                if (poly.Count == 3) { list.Add(tri[t]); list.Add(tri[t + 1]); list.Add(tri[t + 2]); continue; }

                // Fan from the centroid: no sliver triangles even with several split points on one edge.
                splits++;
                int centroid = attrs.Centroid(tri[t], tri[t + 1], tri[t + 2]);
                for (int i = 0; i < poly.Count; i++)
                {
                    list.Add(centroid);
                    list.Add(poly[i]);
                    list.Add(poly[(i + 1) % poly.Count]);
                }
            }
        }

        if (splits == 0) return null;
        var mesh = new Mesh { indexFormat = attrs.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
        attrs.Apply(mesh);
        mesh.subMeshCount = src.subMeshCount;
        for (int sub = 0; sub < src.subMeshCount; sub++) mesh.SetTriangles(newTris[sub], sub);
        mesh.RecalculateBounds();
        return mesh;
    }

    /// <summary>Growable copy of a mesh's vertex streams used by the T-junction splitter.</summary>
    private sealed class MeshAttrs
    {
        private readonly List<Vector3> _pos, _nrm;
        private readonly List<Vector4> _tan;
        private readonly List<Color> _col;
        private readonly List<Vector2> _uv0, _uv1;

        public int Count => _pos.Count;

        public MeshAttrs(Mesh m)
        {
            _pos = new List<Vector3>(m.vertices);
            _nrm = new List<Vector3>(m.normals);
            _tan = new List<Vector4>(m.tangents);
            _col = new List<Color>(m.colors);
            _uv0 = new List<Vector2>(m.uv);
            _uv1 = new List<Vector2>(m.uv2);
        }

        public int Lerp(int a, int b, float k, Vector3 p)
        {
            _pos.Add(p);
            if (_nrm.Count > 0) _nrm.Add(Vector3.Lerp(_nrm[a], _nrm[b], k).normalized);
            if (_tan.Count > 0) _tan.Add(Vector4.Lerp(_tan[a], _tan[b], k));
            if (_col.Count > 0) _col.Add(Color.Lerp(_col[a], _col[b], k));
            if (_uv0.Count > 0) _uv0.Add(Vector2.Lerp(_uv0[a], _uv0[b], k));
            if (_uv1.Count > 0) _uv1.Add(Vector2.Lerp(_uv1[a], _uv1[b], k));
            return _pos.Count - 1;
        }

        public int Centroid(int a, int b, int c)
        {
            _pos.Add((_pos[a] + _pos[b] + _pos[c]) / 3f);
            if (_nrm.Count > 0) _nrm.Add(((_nrm[a] + _nrm[b] + _nrm[c]) / 3f).normalized);
            if (_tan.Count > 0) _tan.Add((_tan[a] + _tan[b] + _tan[c]) / 3f);
            if (_col.Count > 0) _col.Add((_col[a] + _col[b] + _col[c]) / 3f);
            if (_uv0.Count > 0) _uv0.Add((_uv0[a] + _uv0[b] + _uv0[c]) / 3f);
            if (_uv1.Count > 0) _uv1.Add((_uv1[a] + _uv1[b] + _uv1[c]) / 3f);
            return _pos.Count - 1;
        }

        public void Apply(Mesh m)
        {
            m.SetVertices(_pos);
            if (_nrm.Count > 0) m.SetNormals(_nrm);
            if (_tan.Count > 0) m.SetTangents(_tan);
            if (_col.Count > 0) m.SetColors(_col);
            if (_uv0.Count > 0) m.SetUVs(0, _uv0);
            if (_uv1.Count > 0) m.SetUVs(1, _uv1);
        }
    }

    /// <summary>
    /// Gate leaves are thin one-sided shells with T-junctions along the centre seam and the stepped edges. The PSX vertex
    /// snap opens sub-pixel cracks there and the outside shows through every frame. A dark box just under the leaf
    /// surface (same material, UV and color sampled from the leaf's front face) backs every crack.
    /// </summary>
    private static void AddLeafCores(GameObject instance)
    {
        const float inset = 0.08f, halfThickness = 0.70f;
        foreach (MeshFilter mf in instance.GetComponentsInChildren<MeshFilter>(true))
        {
            string leafName = mf.gameObject.name;
            if (!leafName.StartsWith("Gate_DoorLeaf", StringComparison.Ordinal) || mf.sharedMesh == null) continue;
            if (!mf.TryGetComponent(out MeshRenderer leafRenderer)) continue;

            Mesh leaf = mf.sharedMesh;
            Vector3[] verts = leaf.vertices, normals = leaf.normals;
            Vector2[] uvs = leaf.uv;
            Color[] colors = leaf.colors;
            int sample = -1;
            for (int i = 0; i < verts.Length; i++)
                if (Mathf.Abs(normals[i].z) > 0.9f && Mathf.Abs(verts[i].z) > 0.9f) { sample = i; break; }
            if (sample < 0)
            {
                Debug.LogError($"[{nameof(StationKitBuilder)}] '{leafName}': no front-face vertex to sample for the core.", mf);
                continue;
            }

            Bounds b = leaf.bounds;
            Vector3 min = new(b.min.x + inset, b.min.y + inset, -halfThickness);
            Vector3 max = new(b.max.x - inset, b.max.y - inset, halfThickness);
            var core = new Mesh { name = $"{leafName}_Core" };
            BuildBox(core, min, max, uvs[sample], colors.Length > 0 ? colors[sample] : Color.white);
            MeshVertexSlim.Apply(core, new[] { leafRenderer.sharedMaterial });

            core = SaveMeshAsset(core, $"{PrefabFolder}/{core.name}.asset");

            var go = new GameObject("Core");
            go.transform.SetParent(mf.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = core;
            MeshRenderer r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = leafRenderer.sharedMaterial;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = true;
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }
    }

    private static void BuildBox(Mesh mesh, Vector3 min, Vector3 max, Vector2 uv, Color color)
    {
        var v = new List<Vector3>();
        var n = new List<Vector3>();
        var t = new List<int>();
        void Face(Vector3 normal, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            int i = v.Count;
            v.AddRange(new[] { a, b, c, d });
            for (int k = 0; k < 4; k++) n.Add(normal);
            t.AddRange(new[] { i, i + 1, i + 2, i, i + 2, i + 3 });
        }
        Vector3 p000 = new(min.x, min.y, min.z), p100 = new(max.x, min.y, min.z), p110 = new(max.x, max.y, min.z), p010 = new(min.x, max.y, min.z);
        Vector3 p001 = new(min.x, min.y, max.z), p101 = new(max.x, min.y, max.z), p111 = new(max.x, max.y, max.z), p011 = new(min.x, max.y, max.z);
        // Clockwise seen from outside (Unity front faces).
        Face(Vector3.back, p000, p010, p110, p100);
        Face(Vector3.forward, p101, p111, p011, p001);
        Face(Vector3.left, p001, p011, p010, p000);
        Face(Vector3.right, p100, p110, p111, p101);
        Face(Vector3.up, p010, p011, p111, p110);
        Face(Vector3.down, p000, p100, p101, p001);
        mesh.SetVertices(v);
        mesh.SetNormals(n);
        mesh.SetUVs(0, Enumerable.Repeat(uv, v.Count).ToList());
        mesh.SetColors(Enumerable.Repeat(color, v.Count).ToList());
        mesh.SetTriangles(t, 0);
        mesh.RecalculateBounds();
    }

    private static void AddColliders(GameObject instance, string name, StationModuleCategory cat)
    {
        if (cat == StationModuleCategory.Light) return;

        bool facade = cat is StationModuleCategory.Facade or StationModuleCategory.FacadeCorner or StationModuleCategory.FacadeReturn;
        if (facade && !name.Contains("Base")) return;

        foreach (MeshFilter mf in instance.GetComponentsInChildren<MeshFilter>(true))
        {
            Mesh mesh = mf.sharedMesh;
            if (mesh == null) continue;
            string objectName = mf.gameObject.name;
            if (objectName == "Core") continue; // gate leaf backing box, no collision
            if (objectName.EndsWith("_Rotor", StringComparison.Ordinal) || objectName.EndsWith("Hand", StringComparison.Ordinal)) continue;
            if (objectName.Contains("_Drum_", StringComparison.Ordinal)) continue; // counter drums turn inside the housing

            Bounds local = mesh.bounds;
            Matrix4x4 toModule = instance.transform.worldToLocalMatrix * mf.transform.localToWorldMatrix;
            float minY = toModule.MultiplyPoint3x4(local.min).y;
            if (minY > UnreachableAboveY && cat != StationModuleCategory.Decor) continue;

            if (objectName.StartsWith("Gate_DoorLeaf", StringComparison.Ordinal))
            {
                BoxCollider box = mf.gameObject.AddComponent<BoxCollider>();
                box.center = local.center;
                box.size = local.size;
                continue;
            }

            if (objectName.EndsWith("_Decals", StringComparison.Ordinal)) continue; // decal strips, 4 mm above the wall

            MeshCollider collider = mf.gameObject.AddComponent<MeshCollider>();
            collider.sharedMesh = mesh;
            collider.convex = false;
        }
    }

    private static void AddSpinners(GameObject instance)
    {
        foreach (Transform t in instance.GetComponentsInChildren<Transform>(true))
        {
            if (t.GetComponent<StationPropSpinner>() != null) continue;
            if (t.name.EndsWith("_Rotor_Pivot", StringComparison.Ordinal))
                t.gameObject.AddComponent<StationPropSpinner>();
            else if (t.name.EndsWith("_MinuteHand_Pivot", StringComparison.Ordinal))
                t.gameObject.AddComponent<StationPropSpinner>().DegreesPerSecond = ClockMinuteDegreesPerSecond;
            else if (t.name.EndsWith("_HourHand_Pivot", StringComparison.Ordinal))
                t.gameObject.AddComponent<StationPropSpinner>().DegreesPerSecond = ClockHourDegreesPerSecond;
        }
    }

    /// <summary>Hall_PlatformAltar: StationAltarCounter on the root, digit drums from the lowest (x1) up, plus the sign drum.</summary>
    private static void AddAltarCounter(GameObject instance)
    {
        Transform[] all = instance.GetComponentsInChildren<Transform>(true);
        var drums = new List<Transform>();
        for (int place = 1; place <= 100000; place *= 10)
        {
            Transform drum = all.FirstOrDefault(t => t.name.EndsWith($"_Drum_x{place}_Pivot", StringComparison.Ordinal));
            if (drum == null) break;
            drums.Add(drum);
        }
        if (drums.Count == 0) return;
        Transform sign = all.FirstOrDefault(t => t.name.EndsWith("_Drum_Sign_Pivot", StringComparison.Ordinal));
        if (drums.Count != 5 || sign == null)
            Debug.LogWarning($"[{nameof(StationKitBuilder)}] {instance.name}: {drums.Count} digit drums (expected 5), sign drum {(sign != null ? "found" : "missing")}.");

        // Fake null: GetComponent ?? AddComponent fails on a destroyed component.
        if (!instance.TryGetComponent(out StationAltarCounter counter)) counter = instance.AddComponent<StationAltarCounter>();
        var so = new SerializedObject(counter);
        SerializedProperty list = so.FindProperty("_drums");
        list.arraySize = drums.Count;
        for (int i = 0; i < drums.Count; i++) list.GetArrayElementAtIndex(i).objectReferenceValue = drums[i];
        so.FindProperty("_signDrum").objectReferenceValue = sign;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    private static StationSocket[] CollectSockets(GameObject instance, string module)
    {
        var sockets = new List<StationSocket>();
        foreach (Transform child in instance.transform)
        {
            string n = child.name;
            if (!n.EndsWith("_Socket", StringComparison.Ordinal) || !n.StartsWith(module + "_", StringComparison.Ordinal)) continue;

            string tag = n.Substring(module.Length + 1, n.Length - module.Length - 1 - "_Socket".Length).TrimEnd("0123456789".ToCharArray());
            sockets.Add(new StationSocket
            {
                Name = n,
                Tag = tag,
                Position = child.localPosition,
                Yaw = Mathf.Round(child.localEulerAngles.y * 1000f) / 1000f,
            });
        }
        return sockets.OrderBy(s => s.Name, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Manifest spots: Blender (x, y) -> Unity (-x, -y) on the XZ plane.</summary>
    private static StationFootprint[] ParseFootprint(Dictionary<string, object> module)
    {
        var result = new List<StationFootprint>();
        if (module.TryGetValue("footprint", out object fp) && fp is List<object> points)
        {
            foreach (List<object> p in points.Cast<List<object>>())
                result.Add(new StationFootprint
                {
                    Center = new Vector2(-Convert.ToSingle(p[0], CultureInfo.InvariantCulture), -Convert.ToSingle(p[1], CultureInfo.InvariantCulture)),
                    Radius = Convert.ToSingle(p[2], CultureInfo.InvariantCulture),
                });
        }
        else if (module.TryGetValue("radius", out object r))
        {
            result.Add(new StationFootprint { Center = Vector2.zero, Radius = Convert.ToSingle(r, CultureInfo.InvariantCulture) });
        }
        return result.Where(f => f.Radius > 0f).ToArray();
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = Path.GetDirectoryName(path)!.Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }

    // Minimal JSON parser for the manifest: objects, arrays, strings, numbers, bool, null.

    private static class MiniJson
    {
        public static object Parse(string json)
        {
            int i = 0;
            object value = ParseValue(json, ref i);
            return value;
        }

        private static void SkipWs(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        private static object ParseValue(string s, ref int i)
        {
            SkipWs(s, ref i);
            char c = s[i];
            if (c == '{') return ParseObject(s, ref i);
            if (c == '[') return ParseArray(s, ref i);
            if (c == '"') return ParseString(s, ref i);
            if (s.Length - i >= 4 && string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
            if (s.Length - i >= 5 && string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
            if (s.Length - i >= 4 && string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }

            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            return double.Parse(s.Substring(start, i - start), CultureInfo.InvariantCulture);
        }

        private static Dictionary<string, object> ParseObject(string s, ref int i)
        {
            var result = new Dictionary<string, object>();
            i++; // {
            while (true)
            {
                SkipWs(s, ref i);
                if (s[i] == '}') { i++; return result; }
                string key = ParseString(s, ref i);
                SkipWs(s, ref i);
                i++; // :
                result[key] = ParseValue(s, ref i);
                SkipWs(s, ref i);
                if (s[i] == ',') i++;
            }
        }

        private static List<object> ParseArray(string s, ref int i)
        {
            var result = new List<object>();
            i++; // [
            while (true)
            {
                SkipWs(s, ref i);
                if (s[i] == ']') { i++; return result; }
                result.Add(ParseValue(s, ref i));
                SkipWs(s, ref i);
                if (s[i] == ',') i++;
            }
        }

        private static string ParseString(string s, ref int i)
        {
            var sb = new StringBuilder();
            i++; // "
            while (s[i] != '"')
            {
                if (s[i] == '\\')
                {
                    i++;
                    char e = s[i];
                    if (e == 'u') { sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16)); i += 4; }
                    else sb.Append(e switch { 'n' => '\n', 't' => '\t', 'r' => '\r', _ => e });
                }
                else sb.Append(s[i]);
                i++;
            }
            i++;
            return sb.ToString();
        }
    }
}
