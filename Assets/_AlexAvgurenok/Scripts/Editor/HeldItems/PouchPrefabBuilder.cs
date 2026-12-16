using Avgurenok.API;
using Avgurenok.Gameplay;
using System.Linq;
using Unity.Netcode;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Builds Pouch.prefab from Meat.prefab's contents (NetworkObject flags, rigidbody sync, train sync, dormancy,
/// frost, clip detection, audio): swaps the item class, mesh and collider, then registers it as a network prefab.
/// Saved under a new path, so it gets its own GUID and NetworkObject hash.
/// </summary>
public static class PouchPrefabBuilder
{
    private const string DonorPrefabPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Fuel/Meat.prefab";
    public const string PouchPrefabPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Pouch.prefab";
    private const string ModelPath = "Assets/_AlexAvgurenok/Models/Pouch/Pouch.fbx";
    private const string MaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/Pouch/Mat_Pouch.mat";
    private const string NetworkPrefabsPath = "Assets/DefaultNetworkPrefabs.asset";

    // The source mesh is ~0.54 m tall; a belt pouch is about half that.
    private const float VisualScale = 0.5f;

    [MenuItem("IRON MAW/Items/Rebuild Pouch Prefab")]
    public static void Rebuild()
    {
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
        var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
        Mesh mesh = model != null ? model.GetComponentInChildren<MeshFilter>(true)?.sharedMesh : null;
        if (mesh == null || material == null)
        {
            Debug.LogError($"[PouchPrefabBuilder] Missing {ModelPath} mesh or {MaterialPath}.");
            return;
        }

        BuildPrefab(mesh, material);
        RegisterNetworkPrefab();
        AssetDatabase.SaveAssets();
        Debug.Log($"[PouchPrefabBuilder] Rebuilt {PouchPrefabPath}");
    }

    private static void BuildPrefab(Mesh mesh, Material material)
    {
        GameObject root = PrefabUtility.LoadPrefabContents(DonorPrefabPath);
        try
        {
            root.name = "Pouch";
            root.transform.localScale = Vector3.one;

            HeldItemBase donor = root.GetComponent<HeldItemBase>();
            var pouch = root.AddComponent<Pouch>();
            CopyMatchingProperties(donor, pouch);
            Object.DestroyImmediate(donor);

            foreach (Collider c in root.GetComponents<Collider>()) Object.DestroyImmediate(c);
            foreach (Transform child in root.transform.Cast<Transform>().ToArray()) Object.DestroyImmediate(child.gameObject);

            var visual = new GameObject("Mesh");
            visual.transform.SetParent(root.transform, false);
            var meshObject = new GameObject("Pouch");
            meshObject.transform.SetParent(visual.transform, false);
            meshObject.transform.localScale = Vector3.one * VisualScale;
            meshObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = meshObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;

            var box = root.AddComponent<BoxCollider>();
            box.center = mesh.bounds.center * VisualScale;
            box.size = mesh.bounds.size * VisualScale;

            var body = root.GetComponent<Rigidbody>();
            body.mass = 0.4f;

            var so = new SerializedObject(pouch);
            so.FindProperty("_visualRoot").objectReferenceValue = visual.transform;
            so.FindProperty("_itemSize").intValue = (int)ItemSize.Small;
            so.FindProperty("_isCanBeUsed").boolValue = true;
            so.FindProperty("_audio._pickupClip").intValue = (int)SFXType.PickingUpCloth0;
            so.FindProperty("_audio._useClip").intValue = (int)SFXType.PickingUpCloth0;
            so.FindProperty("_fallSfx").intValue = (int)SFXType.PickingUpCloth0;
            so.FindProperty("_obstacleLayers").intValue =
                LayerMask.GetMask("Default", "TransparentFX", "Water", "Train", "Railroad", "POI");
            so.ApplyModifiedPropertiesWithoutUndo();

            var clip = new SerializedObject(root.GetComponent<HeldItemClipDetector>());
            SetArray(clip.FindProperty("_renderers"), renderer);
            SetArray(clip.FindProperty("_checkColliders"), box);
            clip.ApplyModifiedPropertiesWithoutUndo();

            var networkObject = new SerializedObject(root.GetComponent<NetworkObject>());
            networkObject.FindProperty("InScenePlacedSourceGlobalObjectIdHash").uintValue = 0;
            networkObject.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(root, PouchPrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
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
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PouchPrefabPath);
        if (list == null || prefab == null || list.PrefabList.Any(p => p.Prefab == prefab)) return;

        list.Add(new NetworkPrefab { Prefab = prefab });
        EditorUtility.SetDirty(list);
    }
}
