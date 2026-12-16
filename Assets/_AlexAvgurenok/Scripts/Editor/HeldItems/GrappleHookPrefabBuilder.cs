using Avgurenok.API;
using Avgurenok.Gameplay;
using System.Linq;
using Unity.Netcode;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Builds Instruments/GrappleHook.prefab from Flashlight.prefab's contents (NetworkObject flags, rigidbody and train
/// sync, dormancy, clip detection, audio): swaps the item class, mesh and collider, adds the line (rope ends,
/// LineRenderer + HarpoonRope, GrappleHookView), then registers it as a network prefab.
/// Model: AgentScripts/blender/build_grapple_hook.py -> Models/GrappleHook/GrappleHook.fbx (meshes GrappleHook, RopeTail).
/// </summary>
public static class GrappleHookPrefabBuilder
{
    private const string DonorPrefabPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Instruments/Flashlight.prefab";
    public const string PrefabPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Instruments/GrappleHook.prefab";
    private const string ModelPath = "Assets/_AlexAvgurenok/Models/GrappleHook/GrappleHook.fbx";
    private const string TexturePath = "Assets/_AlexAvgurenok/Models/GrappleHook/T_GrappleHook.png";
    private const string MaterialTemplatePath = "Assets/_AlexAvgurenok/Materials&Textures/Pouch/Mat_Pouch.mat";
    private const string MaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/GrappleHook/Mat_GrappleHook.mat";
    private const string RopeMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/HarpoonLauncher/Mat_HarpoonRope.mat";
    private const string NetworkPrefabsPath = "Assets/DefaultNetworkPrefabs.asset";

    // Model space: +Z = throw direction, origin = grip center. The eye ring the rope is tied to sits behind the grip.
    private static readonly Vector3 EyeRopeEnd = new(0f, 0f, -0.13f);
    private static readonly Vector3 HolderRopeEnd = new(0f, 0f, -0.1f);
    private const float WeightKg = 1.2f;
    private const float RopeWidth = 0.022f;
    /// <summary>Grip center to the front of the blade curve (model +Z).</summary>
    private const float TipLength = 0.41f;
    /// <summary>In-hand rotation: blade down, rolled a little clockwise from the eye.</summary>
    private static readonly Vector3 HoldEuler = new(-12f, 4f, 160f);

    [MenuItem("IRON MAW/Items/Rebuild Grapple Hook")]
    public static void Rebuild()
    {
        Material material = EnsureMaterial();
        var ropeMaterial = AssetDatabase.LoadAssetAtPath<Material>(RopeMaterialPath);
        Mesh[] meshes = AssetDatabase.LoadAllAssetsAtPath(ModelPath).OfType<Mesh>().ToArray();
        Mesh hook = meshes.FirstOrDefault(m => m.name == "GrappleHook");
        Mesh coil = meshes.FirstOrDefault(m => m.name == "RopeTail");
        if (material == null || ropeMaterial == null || hook == null || coil == null)
        {
            Debug.LogError($"[{nameof(GrappleHookPrefabBuilder)}] Missing {ModelPath} meshes (GrappleHook, RopeTail), {MaterialPath} or {RopeMaterialPath}.");
            return;
        }

        BuildPrefab(hook, coil, material, ropeMaterial);
        RegisterNetworkPrefab();
        AssetDatabase.SaveAssets();
        Debug.Log($"[{nameof(GrappleHookPrefabBuilder)}] Rebuilt {PrefabPath} (hook bounds {hook.bounds.size}, coil {coil.bounds.size}).");
    }

    private static Material EnsureMaterial()
    {
        var importer = AssetImporter.GetAtPath(TexturePath) as TextureImporter;
        if (importer != null && (importer.filterMode != FilterMode.Point || importer.mipmapEnabled))
        {
            importer.filterMode = FilterMode.Point;
            importer.mipmapEnabled = false;
            importer.textureCompression = TextureImporterCompression.CompressedHQ;
            importer.SaveAndReimport();
        }
        var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(TexturePath);

        var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
        if (material == null)
        {
            var template = AssetDatabase.LoadAssetAtPath<Material>(MaterialTemplatePath);
            if (template == null || texture == null) return null;
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(MaterialPath)!);
            material = new Material(template) { name = "Mat_GrappleHook" };
            AssetDatabase.CreateAsset(material, MaterialPath);
        }
        if (texture != null && material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", texture);
        if (texture != null && material.HasProperty("_MainTex")) material.SetTexture("_MainTex", texture);
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", Color.white);
        EditorUtility.SetDirty(material);
        return material;
    }

    private static void BuildPrefab(Mesh hookMesh, Mesh coilMesh, Material material, Material ropeMaterial)
    {
        GameObject root = PrefabUtility.LoadPrefabContents(DonorPrefabPath);
        try
        {
            root.name = "GrappleHook";
            root.transform.localScale = Vector3.one;

            HeldItemBase donor = root.GetComponent<HeldItemBase>();
            var hook = root.AddComponent<GrappleHook>();
            CopyMatchingProperties(donor, hook);
            Object.DestroyImmediate(donor);
            root.AddComponent<GrappleHookView>();

            foreach (Collider c in root.GetComponents<Collider>()) Object.DestroyImmediate(c);
            foreach (Transform child in root.transform.Cast<Transform>().ToArray()) Object.DestroyImmediate(child.gameObject);

            var visual = new GameObject("Mesh");
            visual.transform.SetParent(root.transform, false);
            MeshRenderer hookRenderer = AddMesh(visual.transform, "Hook", hookMesh, material);
            Transform projectile = hookRenderer.transform;
            MeshRenderer coilRenderer = AddMesh(projectile, "RopeCoil", coilMesh, material);
            coilRenderer.shadowCastingMode = ShadowCastingMode.Off;
            Transform eye = AddEmpty(projectile, "RopeEnd_Eye", EyeRopeEnd);
            Transform holderEnd = AddEmpty(root.transform, "RopeEnd_Holder", HolderRopeEnd);

            var ropeObject = new GameObject("Rope");
            ropeObject.transform.SetParent(root.transform, false);
            var line = ropeObject.AddComponent<LineRenderer>();
            line.sharedMaterial = ropeMaterial;
            line.widthMultiplier = RopeWidth;
            line.numCapVertices = 0;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.useWorldSpace = true;
            line.enabled = false;
            var rope = ropeObject.AddComponent<HarpoonRope>();

            Bounds bounds = hookMesh.bounds;
            bounds.Encapsulate(coilMesh.bounds);
            var box = root.AddComponent<BoxCollider>();
            box.center = bounds.center;
            box.size = Vector3.Max(bounds.size, new Vector3(0.06f, 0.06f, 0.06f));

            var body = root.GetComponent<Rigidbody>();
            body.mass = WeightKg;

            var so = new SerializedObject(hook);
            so.FindProperty("_visualRoot").objectReferenceValue = visual.transform;
            so.FindProperty("_itemSize").intValue = (int)ItemSize.Small;
            so.FindProperty("_weightKg").floatValue = WeightKg;
            so.FindProperty("_isCanBeUsed").boolValue = true;
            so.FindProperty("_useSoundOnRelease").boolValue = true;
            so.FindProperty("_projectile").objectReferenceValue = projectile;
            so.FindProperty("_projectileRopeEnd").objectReferenceValue = eye;
            so.FindProperty("_holderRopeEnd").objectReferenceValue = holderEnd;
            so.FindProperty("_rope").objectReferenceValue = rope;
            so.FindProperty("_ropeCoil").objectReferenceValue = coilRenderer;
            so.FindProperty("_tipLength").floatValue = TipLength;
            so.FindProperty("_holdEuler").vector3Value = HoldEuler;
            so.ApplyModifiedPropertiesWithoutUndo();

            HeldItemClipDetector clipDetector = root.GetComponent<HeldItemClipDetector>();
            if (clipDetector != null)
            {
                var clip = new SerializedObject(clipDetector);
                SetArray(clip.FindProperty("_renderers"), hookRenderer);
                SetArray(clip.FindProperty("_checkColliders"), box);
                clip.ApplyModifiedPropertiesWithoutUndo();
            }

            var networkObject = new SerializedObject(root.GetComponent<NetworkObject>());
            networkObject.FindProperty("InScenePlacedSourceGlobalObjectIdHash").uintValue = 0;
            networkObject.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    private static MeshRenderer AddMesh(Transform parent, string name, Mesh mesh, Material material)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = go.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        return renderer;
    }

    private static Transform AddEmpty(Transform parent, string name, Vector3 localPosition)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPosition;
        return go.transform;
    }

    /// <summary>Copies every serialized field the two components share by path (the HeldItemBase part).</summary>
    private static void CopyMatchingProperties(Object from, Object to)
    {
        var src = new SerializedObject(from);
        var dst = new SerializedObject(to);
        SerializedProperty it = src.GetIterator();
        for (bool enter = true; it.NextVisible(enter); enter = false)
        {
            if (it.propertyPath == "m_Script") continue;
            if (dst.FindProperty(it.propertyPath) != null) dst.CopyFromSerializedProperty(it);
        }
        dst.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void SetArray(SerializedProperty array, Object single)
    {
        array.arraySize = 1;
        array.GetArrayElementAtIndex(0).objectReferenceValue = single;
    }

    private static void RegisterNetworkPrefab()
    {
        var list = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(NetworkPrefabsPath);
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        if (list == null || prefab == null || list.PrefabList.Any(p => p.Prefab == prefab)) return;

        list.Add(new NetworkPrefab { Prefab = prefab });
        EditorUtility.SetDirty(list);
    }
}
