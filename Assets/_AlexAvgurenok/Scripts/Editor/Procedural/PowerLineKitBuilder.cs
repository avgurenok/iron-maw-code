using Unity.Scripting.LifecycleManagement;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avgurenok.Editor;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// IRON MAW/Railroad/Rebuild Power Line Kit: from PowerLine_Pylon.fbx (powerline_v1.py -- export) builds
///   1. the power line's own materials in Materials&Textures/_powerline, created once and then left to hand edits:
///      IM_PylonSteel = a copy of the station IM_Metal with PSX snow ON; IM_PylonConcrete is remapped to the snowy
///      facade concrete IM_iclined-sidewall-towers (KitMaterialMerge),
///      IM_PylonInsulator / IM_PowerWire = IM_walls with a flat color (no snow: thin parts would turn white);
///      IM_PowerWire always gets the PSX Lit "Wire" option (min screen width). Older copies in _station are moved here
///      (GUIDs kept);
///   2. FBX import settings (Y-up as is, scale 1, material remap by name, readable for the collider);
///   3. the pylon prefab: renderers configured, LOD0 meshes -> MeshCollider, LODGroup from the
///      *_LOD1 / *_LOD2 meshes with the kit's distances (PowerLineLodSettings; rerun after changing them);
///   4. PowerLineKitSO with the wire sockets (the *_Wire_* empties, sorted by name, in pylon space).
/// Idempotent: rerunning overwrites the prefab and kit in place (GUIDs are kept, settings are not touched).
/// </summary>
[NoAutoStaticsCleanup]
public static class PowerLineKitBuilder
{
    private const string ModelPath = "Assets/_AlexAvgurenok/Models/PowerLine/PowerLine_Pylon.fbx";
    private const string StationMaterialFolder = "Assets/_AlexAvgurenok/Materials&Textures/_station";
    private const string MaterialFolder = "Assets/_AlexAvgurenok/Materials&Textures/_powerline";
    private const string MaterialTemplate = StationMaterialFolder + "/IM_walls.mat";
    private const string OutputFolder = "Assets/_AlexAvgurenok/Procedural/Railroad";
    private const string PrefabPath = OutputFolder + "/PowerLine_Pylon.prefab";
    private const string KitPath = "Assets/_AlexAvgurenok/Settings/Procedural/PowerLineKit.asset";
    private const string WireMaterialName = "IM_PowerWire";
    private const string SocketMarker = "_Wire_";
    private const string FootingsSuffix = "_Footings";

    // name -> base color, a copy of MAT_COLORS in powerline_v1.py.
    private static readonly Dictionary<string, Color> NewMaterials = new()
    {
        ["IM_PylonInsulator"] = new Color(0.10f, 0.17f, 0.15f),
        [WireMaterialName] = new Color(0.04f, 0.04f, 0.04f),
    };

    // name -> station material it starts as a copy of (same look as the stations), with snow on.
    private static readonly Dictionary<string, string> SnowyCopies = new()
    {
        ["IM_PylonSteel"] = "IM_Metal",
    };

    // Slots that use a station material directly (KitMaterialMerge): the snowy facade concrete.
    private static readonly string[] MergedSlots = { "IM_PylonConcrete" };

    [MenuItem("IRON MAW/Railroad/Rebuild Power Line Kit")]
    public static void Rebuild()
    {
        if (!File.Exists(ModelPath))
        {
            Debug.LogError($"[{nameof(PowerLineKitBuilder)}] No model at {ModelPath} (run powerline_v1.py -- export and copy it).");
            return;
        }

        Dictionary<string, Material> materials = EnsureMaterials();
        ConfigureImporter(materials);
        var kit = AssetDatabase.LoadAssetAtPath<PowerLineKitSO>(KitPath);
        if (kit == null)
        {
            kit = ScriptableObject.CreateInstance<PowerLineKitSO>();
            AssetDatabase.CreateAsset(kit, KitPath);
        }
        GameObject prefab = BuildPrefab(kit.Lod, out PowerLineSocket[] sockets);
        kit.EditorSetup(prefab, materials[WireMaterialName], sockets);
        EditorUtility.SetDirty(kit);
        AssetDatabase.SaveAssets();

        Debug.Log($"[{nameof(PowerLineKitBuilder)}] ⚡ Power line kit rebuilt: {sockets.Length} wire sockets → {KitPath}", kit);
    }

    private static Dictionary<string, Material> EnsureMaterials()
    {
        var template = AssetDatabase.LoadAssetAtPath<Material>(MaterialTemplate);
        var result = new Dictionary<string, Material>();
        if (!AssetDatabase.IsValidFolder(MaterialFolder))
            AssetDatabase.CreateFolder("Assets/_AlexAvgurenok/Materials&Textures", "_powerline");
        foreach (string name in MergedSlots.Concat(SnowyCopies.Keys).Concat(NewMaterials.Keys))
        {
            if (KitMaterialMerge.TryGetCanonical(KitMaterialMerge.Kit.PowerLine, name, out Material canonical))
            {
                result[name] = canonical;
                continue;
            }
            string path = $"{MaterialFolder}/{name}.mat";
            string oldPath = $"{StationMaterialFolder}/{name}.mat";
            if (AssetDatabase.LoadAssetAtPath<Material>(path) == null && AssetDatabase.LoadAssetAtPath<Material>(oldPath) != null)
                AssetDatabase.MoveAsset(oldPath, path);
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null && SnowyCopies.TryGetValue(name, out string sourceName))
            {
                var source = AssetDatabase.LoadAssetAtPath<Material>($"{StationMaterialFolder}/{sourceName}.mat");
                if (source != null)
                {
                    mat = new Material(source) { name = name };
                    if (mat.HasProperty("_SnowEnabled")) mat.SetFloat("_SnowEnabled", 1f);
                    mat.EnableKeyword("_PSX_SNOW");
                    AssetDatabase.CreateAsset(mat, path);
                    Debug.Log($"[{nameof(PowerLineKitBuilder)}] Created material {path} (copy of {sourceName}, snow on)");
                }
            }
            if (mat == null && template != null && NewMaterials.TryGetValue(name, out Color color))
            {
                mat = new Material(template) { name = name };
                if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", null);
                if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", null);
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
                if (mat.HasProperty("_SnowEnabled")) mat.SetFloat("_SnowEnabled", 0f);
                mat.DisableKeyword("_PSX_SNOW");
                AssetDatabase.CreateAsset(mat, path);
                Debug.Log($"[{nameof(PowerLineKitBuilder)}] Created material {path}");
            }
            if (mat != null) result[name] = mat;
            else Debug.LogWarning($"[{nameof(PowerLineKitBuilder)}] Material {name} not found — the FBX keeps its embedded one.");
        }
        if (!result.TryGetValue(WireMaterialName, out Material wire))
            throw new InvalidOperationException($"[{nameof(PowerLineKitBuilder)}] {WireMaterialName} could not be created (template {MaterialTemplate} missing?).");
        // Min screen width: without it far spans break into sub-pixel dashes (see PSXApplyWire).
        if (wire.HasProperty("_WireEnabled"))
        {
            wire.SetFloat("_WireEnabled", 1f);
            wire.EnableKeyword("_PSX_WIRE");
            // Vertex snapping to the 240-row PSX grid collapses a prism thinner than a grid cell into dashes no
            // matter how wide it is in real pixels; the wire endpoints wobble by < half a cell against the pylon.
            if (wire.HasProperty("_SnapStrength")) wire.SetFloat("_SnapStrength", 0f);
            EditorUtility.SetDirty(wire);
        }
        return result;
    }

    private static void ConfigureImporter(Dictionary<string, Material> materials)
    {
        if (AssetImporter.GetAtPath(ModelPath) is not ModelImporter importer) return;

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
        importer.isReadable = true; // MeshCollider on runtime instances
        importer.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
        importer.materialLocation = ModelImporterMaterialLocation.InPrefab;
        foreach (var kv in materials)
            importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), kv.Key), kv.Value);
        importer.SaveAndReimport();
    }

    private static GameObject BuildPrefab(PowerLineLodSettings lod, out PowerLineSocket[] sockets)
    {
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
        var instance = (GameObject)PrefabUtility.InstantiatePrefab(model);
        try
        {
            instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            var list = new List<PowerLineSocket>();
            foreach (Transform t in instance.GetComponentsInChildren<Transform>(true))
            {
                if (!t.name.Contains(SocketMarker)) continue;
                list.Add(new PowerLineSocket
                {
                    Name = t.name.Substring(t.name.IndexOf(SocketMarker, StringComparison.Ordinal) + SocketMarker.Length),
                    Position = instance.transform.InverseTransformPoint(t.position),
                    Earth = t.name.Contains("Earth"),
                });
            }
            sockets = list.OrderBy(sk => sk.Name, StringComparer.Ordinal).ToArray();

            var levels = new[] { new List<Renderer>(), new List<Renderer>(), new List<Renderer>() };
            foreach (MeshRenderer r in instance.GetComponentsInChildren<MeshRenderer>(true))
            {
                // *_LOD1 / *_LOD2 meshes from powerline_v1.py; the rest is LOD0, footings are shared by all levels.
                string n = r.gameObject.name;
                int level = n.EndsWith("_LOD2", StringComparison.Ordinal) ? 2 : n.EndsWith("_LOD1", StringComparison.Ordinal) ? 1 : 0;
                // The LOD0 mesh itself is the collider (closed, climbable by harpoon); far LODs have none.
                if (level == 0)
                {
                    var collider = r.gameObject.AddComponent<MeshCollider>();
                    collider.sharedMesh = r.GetComponent<MeshFilter>().sharedMesh;
                }
                if (n.EndsWith(FootingsSuffix, StringComparison.Ordinal)) foreach (List<Renderer> l in levels) l.Add(r);
                else levels[level].Add(r);
                // TwoSided: LOD1/2 have faces culled by powerline_v1.py, so open boxes would drop the shadow one-sided.
                r.shadowCastingMode = level == 2 ? ShadowCastingMode.Off : ShadowCastingMode.TwoSided;
                r.receiveShadows = true;
                r.lightProbeUsage = LightProbeUsage.Off;
                r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            }
            PowerLineBuilder.SetupLodGroup(instance, lod, levels.Select(l => l.ToArray()).ToArray(),
                                           lod.PylonLod0, lod.PylonLod1, lod.PylonLod2);
            return PrefabUtility.SaveAsPrefabAsset(instance, PrefabPath);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(instance);
        }
    }
}
