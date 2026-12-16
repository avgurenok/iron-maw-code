using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

/// <summary>
/// Bakes interior lamp light into the train lightmap (TrainBakedLight on the Locomotive.prefab root).
/// Game.unity has no LightingData of its own (procedural world), so the bake runs in a temporary
/// locomotive-only scene; atlases go to T_Cowcatcher_BakedLight_N.exr (uncompressed HDR) and
/// per-renderer index/scale-offset into TrainBakedLight. UV2 comes from Generate Lightmap UVs on
/// Cowcatcher.fbx. Rebake whenever the model or lamps change.
/// </summary>
public static class LocomotiveLightBaker
{
    private const string PrefabPath = "Assets/_AlexAvgurenok/Prefabs/Locomotive.prefab";
    private const string ModelPath = "Assets/_AlexAvgurenok/Models/LOCOMOTIVE_(Cowcatcher)/Cowcatcher.fbx";
    private const string OutputPrefix = "Assets/_AlexAvgurenok/Materials&Textures/_LOCOMOTIVE_Cowcatcher/T_Cowcatcher_BakedLight_";
    private const string TempFolder = "Assets/Temp/TrainLightBake";

    private const string ModelRoot = "Cowcatcher/Body_Pivot";
    private const string InteriorPath = ModelRoot + "/Interior_Group";
    private const string HullPath = ModelRoot + "/Body_Hull";
    private const string LampMeshPrefix = "Interior_Lamp";

    // PSX light is texel-stepped and dithered anyway, so 12.5 cm per texel is plenty.
    // Body_Hull shares a mesh with the outer skin, which also takes atlas space.
    private const int TexelsPerUnit = 8;
    private const int AtlasSize = 512;
    // Bounce only fills dark corners; stronger settings brighten the whole cabin and lose the gloom.
    private const int Bounces = 1;
    private const float IndirectIntensity = 0.5f;

    [MenuItem("IRON MAW/Train/Bake Interior Light")]
    public static void Bake()
    {
        if (Lightmapping.isRunning)
            throw new System.InvalidOperationException("[LocomotiveLightBaker] Another bake is running.");
        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            Scene s = SceneManager.GetSceneAt(i);
            if (s.isDirty || string.IsNullOrEmpty(s.path))
                throw new System.InvalidOperationException($"[LocomotiveLightBaker] Save scene '{s.name}' first — the bake opens a temporary scene.");
        }

        SceneSetup[] setup = EditorSceneManager.GetSceneManagerSetup();
        try
        {
            BakeInTempScene(out Texture2D[] lightmaps, out List<(string path, int index, Vector4 st)> entries);
            string[] paths = lightmaps.Select(CopyLightmap).ToArray();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single); // release the temp scene before deleting it
            WritePrefab(paths, entries);
        }
        finally
        {
            if (setup.Length > 0) EditorSceneManager.RestoreSceneManagerSetup(setup);
            AssetDatabase.DeleteAsset(TempFolder);
        }
    }

    private static void BakeInTempScene(out Texture2D[] lightmaps, out List<(string path, int index, Vector4 st)> entries)
    {
        if (!AssetDatabase.IsValidFolder("Assets/Temp")) AssetDatabase.CreateFolder("Assets", "Temp");
        if (!AssetDatabase.IsValidFolder(TempFolder)) AssetDatabase.CreateFolder("Assets/Temp", "TrainLightBake");

        Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        EditorSceneManager.SaveScene(scene, TempFolder + "/TrainLightBake.unity"); // lightmaps are written next to the scene

        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        var root = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
        root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        if (root.TryGetComponent(out TrainBakedLight old)) Object.DestroyImmediate(old);

        Transform interior = root.transform.Find(InteriorPath);
        Transform hull = root.transform.Find(HullPath);
        if (interior == null || hull == null)
            throw new System.InvalidOperationException($"[LocomotiveLightBaker] {InteriorPath} or {HullPath} is missing.");

        // Only hull and interior take part; wheels, casing and platform are irrelevant to the bake.
        // Rig props parented under the interior (printer paper sheet etc.) use generated meshes and may move,
        // so only Cowcatcher.fbx geometry is baked; the rest keeps realtime lamps.
        var baked = new List<MeshRenderer>();
        foreach (MeshRenderer r in root.GetComponentsInChildren<MeshRenderer>(true))
        {
            Mesh mesh = r.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null;
            bool take = (r.transform.IsChildOf(interior) || r.transform.IsChildOf(hull))
                && mesh != null && AssetDatabase.GetAssetPath(mesh) == ModelPath;
            GameObjectUtility.SetStaticEditorFlags(r.gameObject, take ? StaticEditorFlags.ContributeGI : 0);
            if (!take) continue;

            if (!mesh.HasVertexAttribute(VertexAttribute.TexCoord1))
                throw new System.InvalidOperationException($"[LocomotiveLightBaker] {mesh.name} has no UV2 — enable Generate Lightmap UVs on {ModelPath}.");

            r.receiveGI = ReceiveGI.Lightmaps;
            r.scaleInLightmap = 1f;
            // Lamp shades would shadow their own light; decals sit flush on the wall.
            if (r.name.StartsWith(LampMeshPrefix) || r.sharedMaterials.Any(m => m != null && m.IsKeywordEnabled("_PSX_DECAL")))
                r.shadowCastingMode = ShadowCastingMode.Off;
            baked.Add(r);
        }

        foreach (Light l in root.GetComponentsInChildren<Light>(true))
        {
            bool lamp = l.transform.IsChildOf(interior);
            l.enabled = lamp;
            l.lightmapBakeType = lamp ? LightmapBakeType.Baked : LightmapBakeType.Realtime;
            l.shadows = LightShadows.Hard;
        }

        RenderSettings.skybox = null;
        RenderSettings.sun = null;
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = Color.black;
        RenderSettings.fog = false;
        RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;

        Lightmapping.lightingSettings = new LightingSettings
        {
            name = "TrainLightBake",
            bakedGI = true,
#pragma warning disable CS0618 // Enlighten realtime GI is deprecated; keep it explicitly off.
            realtimeGI = false,
#pragma warning restore CS0618
            lightmapper = LightingSettings.Lightmapper.ProgressiveGPU,
            lightmapResolution = TexelsPerUnit,
            lightmapMaxSize = AtlasSize,
            lightmapPadding = 2,
            directionalityMode = LightmapsMode.NonDirectional,
            lightmapCompression = LightmapCompression.None,
            ao = false,
            maxBounces = Bounces,
            indirectScale = IndirectIntensity,
            directSampleCount = 32,
            indirectSampleCount = 256,
            environmentSampleCount = 16,
        };

        if (!Lightmapping.Bake())
            throw new System.InvalidOperationException("[LocomotiveLightBaker] Lightmapping.Bake failed — see the console.");

        lightmaps = LightmapSettings.lightmaps.Select(m => m.lightmapColor).ToArray();
        entries = new List<(string, int, Vector4)>();
        foreach (MeshRenderer r in baked)
        {
            if (r.lightmapIndex < 0 || r.lightmapIndex >= lightmaps.Length)
            {
                Debug.LogWarning($"[LocomotiveLightBaker] {r.name} got no lightmap (index {r.lightmapIndex}).");
                continue;
            }
            entries.Add((AnimationUtility.CalculateTransformPath(r.transform, root.transform), r.lightmapIndex, r.lightmapScaleOffset));
        }
    }

    // Overwrite bytes in place so the texture GUID, and the prefab reference, survive.
    private static string CopyLightmap(Texture2D lightmap, int index)
    {
        string output = OutputPrefix + index + ".exr";
        File.Copy(AssetDatabase.GetAssetPath(lightmap), output, true);
        AssetDatabase.ImportAsset(output, ImportAssetOptions.ForceSynchronousImport);

        var importer = (TextureImporter)AssetImporter.GetAtPath(output);
        importer.textureType = TextureImporterType.Default;
        importer.sRGBTexture = false;
        importer.mipmapEnabled = false;
        importer.alphaSource = TextureImporterAlphaSource.None;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.filterMode = FilterMode.Bilinear;
        importer.npotScale = TextureImporterNPOTScale.None;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.maxTextureSize = AtlasSize;
        // Uncompressed HDR: lamp light exceeds 1 and WebGL lacks BC6H/ASTC HDR. RGB9E5 (4 B/px, WebGL2 core,
        // filterable) halves RGBAHalf; the shader reads .rgb only.
        importer.SetPlatformTextureSettings(new TextureImporterPlatformSettings
        {
            name = "WebGL",
            overridden = true,
            maxTextureSize = AtlasSize,
            format = TextureImporterFormat.RGB9E5,
        });
        importer.SaveAndReimport();
        return output;
    }

    private static void WritePrefab(string[] lightmapPaths, List<(string path, int index, Vector4 st)> entries)
    {
        GameObject root = PrefabUtility.LoadPrefabContents(PrefabPath);
        try
        {
            TrainBakedLight light = root.GetComponent<TrainBakedLight>();
            if (light == null) light = root.AddComponent<TrainBakedLight>();

            var so = new SerializedObject(light);
            SerializedProperty maps = so.FindProperty("_lightmaps");
            maps.arraySize = lightmapPaths.Length;
            for (int i = 0; i < lightmapPaths.Length; i++)
                maps.GetArrayElementAtIndex(i).objectReferenceValue = AssetDatabase.LoadAssetAtPath<Texture2D>(lightmapPaths[i]);
            SerializedProperty list = so.FindProperty("_entries");
            list.arraySize = entries.Count;
            for (int i = 0; i < entries.Count; i++)
            {
                Transform t = root.transform.Find(entries[i].path);
                SerializedProperty e = list.GetArrayElementAtIndex(i);
                e.FindPropertyRelative("Renderer").objectReferenceValue = t != null ? t.GetComponent<Renderer>() : null;
                e.FindPropertyRelative("Lightmap").intValue = entries[i].index;
                e.FindPropertyRelative("ScaleOffset").vector4Value = entries[i].st;
            }
            so.ApplyModifiedPropertiesWithoutUndo();
            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
        Debug.Log($"[LocomotiveLightBaker] Baked {entries.Count} renderers into {lightmapPaths.Length} atlas(es) {OutputPrefix}N.exr");
    }
}
