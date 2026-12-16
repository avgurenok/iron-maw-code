using Avgurenok.API;
using Avgurenok.Gameplay;
using System.Linq;
using Unity.Netcode;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Builds the coffin Carrier good from Models/Coffin/Coffin.fbx (meshes Coffin_Body, Coffin_Lid; length along Z,
/// head end at -Z, origin = floor center), idempotent:
///  • CoffinMount.prefab (standing, lid/cross toward the installer, lid stands beside the coffin, leaning on it) and
///    CoffinMountLying.prefab (lid slides aside): CoffinMount + CoffinRiseView, model under a "Coffin" frame, body and
///    lid box colliders, exit points. The item installs <see cref="InstallPose"/>; both prefabs stay built and registered.
///  • Coffin.prefab: the carried Big item (CoffinItem, train-only MountPlacementRules), from CoalBig.prefab's contents.
///  • Mat_Coffin_* (PSX Lit from Mat_Pouch, point-filtered textures), both prefabs in DefaultNetworkPrefabs.
/// Model source: E:/Programs/3d/3d_Models/Coffin/Coffin.blend. Rerun after any model change.
/// </summary>
public static class CoffinPrefabBuilder
{
    private const string ModelPath = "Assets/_AlexAvgurenok/Models/Coffin/Coffin.fbx";
    private const string TextureFolder = "Assets/_AlexAvgurenok/Models/Coffin";
    private const string MaterialFolder = "Assets/_AlexAvgurenok/Materials&Textures/Coffin";
    private const string MaterialTemplatePath = "Assets/_AlexAvgurenok/Materials&Textures/Pouch/Mat_Pouch.mat";
    private const string HologramMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/HarpoonLauncher/Mat_PlacementHologram.mat";
    private const string DonorPrefabPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Fuel/CoalBig.prefab";
    public const string ItemPrefabPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Deployables/Coffin.prefab";
    public const string MountPrefabPath = "Assets/_AlexAvgurenok/Prefabs/Interactables/Deployables/CoffinMount.prefab";
    public const string LyingMountPrefabPath = "Assets/_AlexAvgurenok/Prefabs/Interactables/Deployables/CoffinMountLying.prefab";

    private enum Pose { Standing, Lying }

    /// <summary>
    /// What the carried coffin installs. Standing (2026-11-29): the Carrier has little floor. Lying is kept built and
    /// working for when extra cars arrive: switch here and rerun.
    /// </summary>
    private const Pose InstallPose = Pose.Standing;
    private const string NetworkPrefabsPath = "Assets/DefaultNetworkPrefabs.asset";
    private const string BodyName = "Coffin_Body";
    private const string LidName = "Coffin_Lid";
    // Heavy but lighter than the launcher (60, ItemWeightRules.HeavyKg).
    private const float WeightKg = 45f;

    // Exit spots in mount space (y = floor), in order of preference; yaw = the way the revived faces.
    // Lying: both long sides first, then the foot and head ends.
    private static readonly (string Name, Vector3 Position, float Yaw)[] LyingExits =
    {
        ("Exit_Right", new Vector3(0.78f, 0f, 0.1f), 90f),
        ("Exit_Left", new Vector3(-0.78f, 0f, 0.1f), -90f),
        ("Exit_Foot", new Vector3(0f, 0f, 1.45f), 0f),
        ("Exit_Head", new Vector3(0f, 0f, -1.45f), 180f),
    };

    // Standing: the lid (cross) faces the installer at -Z. Straight out first, then the front diagonals, the sides
    // and last behind it (a coffin backed into a corner or wedged between others still finds a way out).
    private static readonly (string Name, Vector3 Position, float Yaw)[] StandingExits =
    {
        ("Exit_Front", new Vector3(0f, 0f, -0.78f), 180f),
        ("Exit_FrontRight", new Vector3(0.62f, 0f, -0.62f), 180f),
        ("Exit_FrontLeft", new Vector3(-0.62f, 0f, -0.62f), 180f),
        ("Exit_Right", new Vector3(0.78f, 0f, 0f), 90f),
        ("Exit_Left", new Vector3(-0.78f, 0f, 0f), -90f),
        ("Exit_Back", new Vector3(0f, 0f, 0.78f), 0f),
    };

    /// <summary>Standing: head end (-Z) up, lid (+Y) toward the installer (-Z of the mount).</summary>
    private static readonly Quaternion StandingRotation = Quaternion.Euler(0f, 180f, 0f) * Quaternion.Euler(90f, 0f, 0f);

    [MenuItem("IRON MAW/Items/Rebuild Coffin")]
    public static void Rebuild()
    {
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
        if (model == null || model.transform.Find(BodyName) == null || model.transform.Find(LidName) == null)
        {
            Debug.LogError($"[{nameof(CoffinPrefabBuilder)}] {ModelPath} missing or without {BodyName}/{LidName}.");
            return;
        }
        var hologram = AssetDatabase.LoadAssetAtPath<Material>(HologramMaterialPath);
        if (hologram == null)
        {
            Debug.LogError($"[{nameof(CoffinPrefabBuilder)}] Missing {HologramMaterialPath} (run Rebuild Harpoon Launcher once).");
            return;
        }

        System.IO.Directory.CreateDirectory(MaterialFolder);
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(ItemPrefabPath)!);
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(MountPrefabPath)!);

        Material[] bodyMaterials = MaterialsFor(model.transform.Find(BodyName));
        Material[] lidMaterials = MaterialsFor(model.transform.Find(LidName));
        if (bodyMaterials == null || lidMaterials == null) return;

        BuildMount(model.transform, bodyMaterials, lidMaterials, Pose.Standing, MountPrefabPath);
        BuildMount(model.transform, bodyMaterials, lidMaterials, Pose.Lying, LyingMountPrefabPath);
        BuildItem(model.transform, bodyMaterials, lidMaterials, hologram);
        Link();
        RegisterNetworkPrefabs();
        AssetDatabase.SaveAssets();
        Debug.Log($"[{nameof(CoffinPrefabBuilder)}] Rebuilt {MountPrefabPath} and {ItemPrefabPath}.");
    }

    // ─── Materials ───────────────────────────────────────────────────────────

    /// <summary>FBX material M_Coffin_X -> Mat_Coffin_X (PSX Lit) with T_Coffin_X.png, point-filtered.</summary>
    private static Material[] MaterialsFor(Transform part)
    {
        Material[] source = part.GetComponent<MeshRenderer>().sharedMaterials;
        var result = new Material[source.Length];
        var template = AssetDatabase.LoadAssetAtPath<Material>(MaterialTemplatePath);
        if (template == null)
        {
            Debug.LogError($"[{nameof(CoffinPrefabBuilder)}] Missing {MaterialTemplatePath}.");
            return null;
        }
        for (int i = 0; i < source.Length; i++)
        {
            string suffix = source[i] != null ? source[i].name.Replace("M_Coffin_", "") : "Wood";
            result[i] = EnsureMaterial(suffix, template);
        }
        return result;
    }

    private static Material EnsureMaterial(string suffix, Material template)
    {
        string texturePath = $"{TextureFolder}/T_Coffin_{suffix}.png";
        var importer = AssetImporter.GetAtPath(texturePath) as TextureImporter;
        if (importer != null && (importer.filterMode != FilterMode.Point || importer.mipmapEnabled))
        {
            importer.filterMode = FilterMode.Point;
            importer.mipmapEnabled = false;
            importer.textureCompression = TextureImporterCompression.CompressedHQ;
            importer.SaveAndReimport();
        }
        var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath);
        if (texture == null) Debug.LogError($"[{nameof(CoffinPrefabBuilder)}] Missing {texturePath}.");

        string materialPath = $"{MaterialFolder}/Mat_Coffin_{suffix}.mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
        if (material == null)
        {
            material = new Material(template) { name = $"Mat_Coffin_{suffix}" };
            AssetDatabase.CreateAsset(material, materialPath);
        }
        if (texture != null && material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", texture);
        if (texture != null && material.HasProperty("_MainTex")) material.SetTexture("_MainTex", texture);
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", Color.white);
        EditorUtility.SetDirty(material);
        return material;
    }

    // ─── Mount ───────────────────────────────────────────────────────────────

    private static void BuildMount(Transform model, Material[] bodyMaterials, Material[] lidMaterials, Pose pose, string path)
    {
        var root = new GameObject(pose == Pose.Standing ? "CoffinMount" : "CoffinMountLying");
        try
        {
            // "Coffin" = the model's frame (head -Z, lid +Y); the mount root stays on the floor, facing the installer's way.
            var frame = new GameObject("Coffin").transform;
            frame.SetParent(root.transform, false);
            MeshRenderer body = CopyMesh(model.Find(BodyName), frame, bodyMaterials);
            MeshRenderer lid = CopyMesh(model.Find(LidName), frame, lidMaterials);
            BoxCollider bodyBox = AddBox(body.gameObject);
            BoxCollider lidBox = AddBox(lid.gameObject);

            Bounds whole = body.GetComponent<MeshFilter>().sharedMesh.bounds;
            whole.Encapsulate(lid.GetComponent<MeshFilter>().sharedMesh.bounds);
            if (pose == Pose.Standing)
            {
                // Foot end (+Z max) on the floor, depth (back y 0 .. lid top) centered on the root.
                frame.localRotation = StandingRotation;
                frame.localPosition = new Vector3(0f, whole.max.z, whole.max.y * 0.5f);
            }

            var exitSpec = pose == Pose.Standing ? StandingExits : LyingExits;
            var exits = new Transform[exitSpec.Length];
            for (int i = 0; i < exitSpec.Length; i++)
            {
                var t = new GameObject(exitSpec[i].Name).transform;
                t.SetParent(root.transform, false);
                t.SetLocalPositionAndRotation(exitSpec[i].Position, Quaternion.Euler(0f, exitSpec[i].Yaw, 0f));
                exits[i] = t;
            }

            var netObj = root.AddComponent<NetworkObject>();
            var netSo = new SerializedObject(netObj);
            netSo.FindProperty("AutoObjectParentSync").boolValue = false;
            netSo.FindProperty("DontDestroyWithOwner").boolValue = true;
            netSo.ApplyModifiedPropertiesWithoutUndo();

            var rise = root.AddComponent<CoffinRiseView>();
            var riseSo = new SerializedObject(rise);
            riseSo.FindProperty("_frame").objectReferenceValue = frame;
            riseSo.FindProperty("_skipSit").boolValue = pose == Pose.Standing;
            riseSo.ApplyModifiedPropertiesWithoutUndo();

            var mount = root.AddComponent<CoffinMount>();
            var so = new SerializedObject(mount);
            so.FindProperty("_lid").objectReferenceValue = lid.transform;
            so.FindProperty("_lidCollider").objectReferenceValue = lidBox;
            if (pose == Pose.Standing)
            {
                // Spent lid: turned edge-on (outer face outward), stood beside the coffin on its +X side (model space),
                // top edge leaning on the body, centered on the body's depth, bottom end on the floor.
                const float leanDeg = 11f;
                float sin = Mathf.Sin(leanDeg * Mathf.Deg2Rad), cos = Mathf.Cos(leanDeg * Mathf.Deg2Rad);
                Bounds bodyBounds = body.GetComponent<MeshFilter>().sharedMesh.bounds;
                Bounds lidBounds = lid.GetComponent<MeshFilter>().sharedMesh.bounds;
                Vector3 lidCenter = lid.transform.localPosition + lidBounds.center;
                Vector3 ext = lidBounds.extents;
                Vector3 target = new(
                    bodyBounds.max.x + ext.z * sin * 0.75f + ext.y * cos + 0.01f,
                    bodyBounds.center.y,
                    lidCenter.z - Mathf.Max(0f, ext.y * sin - ext.z * (1f - cos)));
                so.FindProperty("_lidHinge").vector3Value = lidCenter;
                so.FindProperty("_lidOpenEuler").vector3Value = new Vector3(0f, leanDeg, -90f);
                so.FindProperty("_lidOpenOffset").vector3Value = target - lidCenter;
            }
            else
            {
                so.FindProperty("_lidHinge").vector3Value = Vector3.zero;
                so.FindProperty("_lidOpenEuler").vector3Value = new Vector3(0f, -8f, -4f);
                so.FindProperty("_lidOpenOffset").vector3Value = new Vector3(0.34f, -0.03f, -0.12f);
            }
            so.FindProperty("_body").objectReferenceValue = bodyBox;
            so.FindProperty("_riseView").objectReferenceValue = rise;
            so.FindProperty("_exitBlockers").intValue =
                // WorldItem: a corpse on the exit (often the previous revive's) must block it, not be stood on.
                LayerMask.GetMask("Default", "TransparentFX", "Train", "Railroad", "POI", "DefaultPlayer", "Creature", "WorldItem");
            SetArray(so.FindProperty("_exitPoints"), exits);
            SetArray(so.FindProperty("_outlineRenderers"), new Object[] { body, lid });
            so.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(root, path);
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }

    // ─── Item ────────────────────────────────────────────────────────────────

    private static void BuildItem(Transform model, Material[] bodyMaterials, Material[] lidMaterials, Material hologram)
    {
        GameObject root = PrefabUtility.LoadPrefabContents(DonorPrefabPath);
        try
        {
            root.name = "Coffin";
            root.transform.localScale = Vector3.one;

            HeldItemBase donor = root.GetComponent<HeldItemBase>();
            var item = root.AddComponent<CoffinItem>();
            CopyMatchingProperties(donor, item);
            Object.DestroyImmediate(donor);

            foreach (Collider c in root.GetComponents<Collider>()) Object.DestroyImmediate(c);
            foreach (Transform child in root.transform.Cast<Transform>().ToArray()) Object.DestroyImmediate(child.gameObject);

            // Root at the coffin's middle so the in-hand pose turns around what the player sees.
            var visual = new GameObject("Mesh").transform;
            visual.SetParent(root.transform, false);
            visual.localPosition = new Vector3(0f, -0.26f, 0f);
            MeshRenderer body = CopyMesh(model.Find(BodyName), visual, bodyMaterials);
            MeshRenderer lid = CopyMesh(model.Find(LidName), visual, lidMaterials);

            Bounds bounds = body.GetComponent<MeshFilter>().sharedMesh.bounds;
            bounds.Encapsulate(lid.GetComponent<MeshFilter>().sharedMesh.bounds);
            var box = root.AddComponent<BoxCollider>();
            box.center = visual.localPosition + bounds.center;
            box.size = bounds.size;

            root.GetComponent<Rigidbody>().mass = 25f;

            var so = new SerializedObject(item);
            so.FindProperty("_visualRoot").objectReferenceValue = visual;
            so.FindProperty("_itemSize").intValue = (int)ItemSize.Big;
            so.FindProperty("_weightKg").floatValue = WeightKg;
            so.FindProperty("_isCanBeUsed").boolValue = true;
            so.FindProperty("_audio._useClip").intValue = (int)SFXType.None;
            so.FindProperty("_audio._pickupClip").intValue = (int)SFXType.WoodBoxBigPickingUp0;
            // Carried across the body at waist height, low enough to see over.
            so.FindProperty("_holdOffset").vector3Value = new Vector3(0f, -0.85f, 0.75f);
            so.FindProperty("_carryEuler").vector3Value = new Vector3(0f, 90f, 0f);
            so.FindProperty("_hologramMaterial").objectReferenceValue = hologram;
            so.FindProperty("_noFootingNotice").stringValue = "THE COFFIN MUST BE BOLTED TO THE CARRIER.";
            so.FindProperty("_refusedNotice").stringValue = "THE COFFIN DID NOT TAKE HOLD.";
            SerializedProperty placement = so.FindProperty("_placement");
            // Volume above the support, mount space (the box is lifted 2 cm off the floor by its center).
            (Vector3 center, Vector3 size) = InstallPose == Pose.Standing
                ? (new Vector3(0f, 1.06f, 0f), new Vector3(0.72f, 2.04f, 0.54f))
                : (new Vector3(0f, 0.27f, 0f), new Vector3(0.72f, 0.48f, 2.06f));
            placement.FindPropertyRelative("_footprintCenter").vector3Value = center;
            placement.FindPropertyRelative("_footprintSize").vector3Value = size;
            placement.FindPropertyRelative("_cannonCenter").vector3Value = center;
            placement.FindPropertyRelative("_cannonSize").vector3Value = size;
            placement.FindPropertyRelative("_trainOnly").boolValue = true;
            placement.FindPropertyRelative("_probeCorners").boolValue = true;
            so.ApplyModifiedPropertiesWithoutUndo();

            if (root.TryGetComponent(out HeldItemClipDetector clipDetector))
            {
                var clip = new SerializedObject(clipDetector);
                SetArray(clip.FindProperty("_renderers"), new Object[] { body, lid });
                SetArray(clip.FindProperty("_checkColliders"), new Object[] { box });
                clip.ApplyModifiedPropertiesWithoutUndo();
            }

            var networkObject = new SerializedObject(root.GetComponent<NetworkObject>());
            networkObject.FindProperty("InScenePlacedSourceGlobalObjectIdHash").uintValue = 0;
            networkObject.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(root, ItemPrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    private static void Link()
    {
        var itemPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(ItemPrefabPath);
        var mountPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(InstallPose == Pose.Standing ? MountPrefabPath : LyingMountPrefabPath);

        foreach (string path in new[] { MountPrefabPath, LyingMountPrefabPath })
        {
            GameObject mountRoot = PrefabUtility.LoadPrefabContents(path);
            try
            {
                var so = new SerializedObject(mountRoot.GetComponent<CoffinMount>());
                so.FindProperty("_itemPrefab").objectReferenceValue = itemPrefab.GetComponent<NetworkObject>();
                so.ApplyModifiedPropertiesWithoutUndo();
                PrefabUtility.SaveAsPrefabAsset(mountRoot, path);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(mountRoot);
            }
        }

        GameObject itemRoot = PrefabUtility.LoadPrefabContents(ItemPrefabPath);
        try
        {
            var so = new SerializedObject(itemRoot.GetComponent<CoffinItem>());
            so.FindProperty("_mountPrefab").objectReferenceValue = mountPrefab.GetComponent<NetworkObject>();
            so.ApplyModifiedPropertiesWithoutUndo();
            PrefabUtility.SaveAsPrefabAsset(itemRoot, ItemPrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(itemRoot);
        }
    }

    private static void RegisterNetworkPrefabs()
    {
        var list = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(NetworkPrefabsPath);
        if (list == null)
        {
            Debug.LogError($"[{nameof(CoffinPrefabBuilder)}] Missing {NetworkPrefabsPath}.");
            return;
        }
        foreach (string path in new[] { MountPrefabPath, LyingMountPrefabPath, ItemPrefabPath })
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null || list.PrefabList.Any(p => p.Prefab == prefab)) continue;
            list.Add(new NetworkPrefab { Prefab = prefab });
        }
        EditorUtility.SetDirty(list);
    }

    // ─── Helpers ─────────────────────────────────────────────────────────────

    private static MeshRenderer CopyMesh(Transform source, Transform parent, Material[] materials)
    {
        var copy = new GameObject(source.name);
        copy.transform.SetParent(parent, false);
        copy.transform.SetLocalPositionAndRotation(source.localPosition, source.localRotation);
        copy.AddComponent<MeshFilter>().sharedMesh = source.GetComponent<MeshFilter>().sharedMesh;
        var renderer = copy.AddComponent<MeshRenderer>();
        renderer.sharedMaterials = materials;
        return renderer;
    }

    private static BoxCollider AddBox(GameObject meshObject)
    {
        Bounds bounds = meshObject.GetComponent<MeshFilter>().sharedMesh.bounds;
        var box = meshObject.AddComponent<BoxCollider>();
        box.center = bounds.center;
        box.size = bounds.size;
        return box;
    }

    private static void SetArray(SerializedProperty array, Object[] values)
    {
        array.arraySize = values.Length;
        for (int i = 0; i < values.Length; i++) array.GetArrayElementAtIndex(i).objectReferenceValue = values[i];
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
}
