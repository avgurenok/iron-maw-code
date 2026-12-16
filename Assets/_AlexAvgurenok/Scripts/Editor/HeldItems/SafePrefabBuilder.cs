using Avgurenok.API;
using Avgurenok.Gameplay;
using System.Linq;
using Unity.Netcode;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Builds the Carrier safe and its $100 banknote from Models/Safe (Safe.fbx: Safe_Body, Safe_Door > Safe_Dial +
/// Safe_Handle, front +Z in the FBX root, origin = floor center; Banknote.fbx: Banknote_Body, face up), idempotent:
///  • SafeMount.prefab: SafeMount, model under a "Safe" frame turned so the door faces the installer (-Z), five shell
///    box colliders (hollow: notes lie inside and stay pickable), a door box collider, NoteSpot on the cavity floor.
///  • Safe.prefab: the carried Big item (SafeItem, train-only MountPlacementRules), from CoalBig.prefab's contents.
///  • Banknote.prefab: Small Banknote (thick 3 cm collider, burns as small trash), from CoalSmall.prefab's contents.
///  • Mat_Safe_* / Mat_Banknote (PSX Lit from Mat_Pouch, point-filtered textures), prefabs in DefaultNetworkPrefabs.
/// Model source: AgentScripts/blender/safe_model.py (+ safe_export.py) -> E:/Programs/3d/3d_Models/Safe/Safe.blend.
/// </summary>
public static class SafePrefabBuilder
{
    private const string ModelFolder = "Assets/_AlexAvgurenok/Models/Safe";
    private const string ModelPath = ModelFolder + "/Safe.fbx";
    private const string NoteModelPath = ModelFolder + "/Banknote.fbx";
    private const string MaterialFolder = "Assets/_AlexAvgurenok/Materials&Textures/Safe";
    private const string MaterialTemplatePath = "Assets/_AlexAvgurenok/Materials&Textures/Pouch/Mat_Pouch.mat";
    private const string HologramMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/HarpoonLauncher/Mat_PlacementHologram.mat";
    private const string BigDonorPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Fuel/CoalBig.prefab";
    private const string SmallDonorPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Fuel/CoalSmall.prefab";
    public const string ItemPrefabPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Deployables/Safe.prefab";
    public const string MountPrefabPath = "Assets/_AlexAvgurenok/Prefabs/Interactables/Deployables/SafeMount.prefab";
    public const string BanknotePrefabPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Banknote.prefab";
    private const string NetworkPrefabsPath = "Assets/DefaultNetworkPrefabs.asset";

    private const string BodyName = "Safe_Body";
    private const string DoorName = "Safe_Door";
    private const string DialName = "Safe_Dial";
    private const string HandleName = "Safe_Handle";
    private const string NoteName = "Banknote_Body";

    // Shell in mount space, mirrors safe_model.py P (W 0.80, D 0.72, H 0.84, feet 0.05, wall 0.07): x across,
    // z depth (door side -0.36), y up. The floor box reaches down to the feet.
    private const float W = 0.80f, D = 0.72f, Feet = 0.05f, H = 0.84f, Wall = 0.07f;
    // Cavity floor top, between the closed door plug (z -0.31) and the back wall (z 0.29).
    private static readonly Vector3 NoteSpot = new(0f, Feet + Wall, -0.01f);

    // Heavy (launcher 60, coffin 45).
    private const float WeightKg = 55f;
    // Note: paper sheet scale (user 2026-11-30: big and visible), a bit thicker than the sheet's 2 cm collider.
    private static readonly Vector3 NoteCollider = new(0.46f, 0.03f, 0.195f);

    [MenuItem("IRON MAW/Items/Rebuild Safe")]
    public static void Rebuild()
    {
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
        var noteModel = AssetDatabase.LoadAssetAtPath<GameObject>(NoteModelPath);
        Transform door = model != null ? model.transform.Find(DoorName) : null;
        if (model == null || model.transform.Find(BodyName) == null || door == null || door.Find(DialName) == null
            || door.Find(HandleName) == null || NoteMesh(noteModel) == null)
        {
            Debug.LogError($"[{nameof(SafePrefabBuilder)}] {ModelPath} / {NoteModelPath} missing or without the expected parts.");
            return;
        }
        var hologram = AssetDatabase.LoadAssetAtPath<Material>(HologramMaterialPath);
        if (hologram == null)
        {
            Debug.LogError($"[{nameof(SafePrefabBuilder)}] Missing {HologramMaterialPath} (run Rebuild Harpoon Launcher once).");
            return;
        }

        System.IO.Directory.CreateDirectory(MaterialFolder);
        foreach (string p in new[] { ItemPrefabPath, MountPrefabPath, BanknotePrefabPath })
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);

        BuildBanknote(NoteMesh(noteModel));
        BuildMount(model.transform);
        BuildItem(model.transform, hologram);
        Link();
        RegisterNetworkPrefabs();
        AssetDatabase.SaveAssets();
        Debug.Log($"[{nameof(SafePrefabBuilder)}] Rebuilt {MountPrefabPath}, {ItemPrefabPath} and {BanknotePrefabPath}.");
    }

    /// <summary>A single-mesh FBX imports its mesh on the root (no Banknote_Body child).</summary>
    private static Transform NoteMesh(GameObject noteModel)
    {
        if (noteModel == null) return null;
        Transform child = noteModel.transform.Find(NoteName);
        if (child != null) return child;
        return noteModel.TryGetComponent(out MeshFilter _) ? noteModel.transform : null;
    }

    // ─── Materials ───────────────────────────────────────────────────────────

    /// <summary>FBX material M_X -> Mat_X (PSX Lit) with T_X.png, point-filtered.</summary>
    private static Material[] MaterialsFor(Transform part)
    {
        Material[] source = part.GetComponent<MeshRenderer>().sharedMaterials;
        var template = AssetDatabase.LoadAssetAtPath<Material>(MaterialTemplatePath);
        if (template == null)
        {
            Debug.LogError($"[{nameof(SafePrefabBuilder)}] Missing {MaterialTemplatePath}.");
            return source;
        }
        var result = new Material[source.Length];
        for (int i = 0; i < source.Length; i++)
            result[i] = EnsureMaterial(source[i] != null ? source[i].name.Replace("M_", "") : "Safe_Paint", template);
        return result;
    }

    private static Material EnsureMaterial(string suffix, Material template)
    {
        string texturePath = $"{ModelFolder}/T_{suffix}.png";
        var importer = AssetImporter.GetAtPath(texturePath) as TextureImporter;
        if (importer != null && (importer.filterMode != FilterMode.Point || importer.mipmapEnabled
                                 || importer.textureCompression != TextureImporterCompression.Uncompressed))
        {
            importer.filterMode = FilterMode.Point;
            importer.mipmapEnabled = false;
            // Tiny pixel-art textures: compression smears single-pixel ticks and digits.
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.SaveAndReimport();
        }
        var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath);
        if (texture == null) Debug.LogError($"[{nameof(SafePrefabBuilder)}] Missing {texturePath}.");

        string materialPath = $"{MaterialFolder}/Mat_{suffix}.mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
        if (material == null)
        {
            material = new Material(template) { name = $"Mat_{suffix}" };
            AssetDatabase.CreateAsset(material, materialPath);
        }
        if (texture != null && material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", texture);
        if (texture != null && material.HasProperty("_MainTex")) material.SetTexture("_MainTex", texture);
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", Color.white);
        EditorUtility.SetDirty(material);
        return material;
    }

    // ─── Model copy ──────────────────────────────────────────────────────────

    /// <summary>Safe frame: FBX root turned 180 deg (door to -Z), parts copied with their hierarchy and pivots.</summary>
    private static (Transform Frame, MeshRenderer Body, MeshRenderer Door, MeshRenderer Dial, MeshRenderer Handle) CopySafe(Transform model, Transform parent)
    {
        var frame = new GameObject("Safe").transform;
        frame.SetParent(parent, false);
        frame.localRotation = Quaternion.Euler(0f, 180f, 0f);
        Transform srcDoor = model.Find(DoorName);
        MeshRenderer body = CopyMesh(model.Find(BodyName), frame);
        MeshRenderer door = CopyMesh(srcDoor, frame);
        MeshRenderer dial = CopyMesh(srcDoor.Find(DialName), door.transform);
        MeshRenderer handle = CopyMesh(srcDoor.Find(HandleName), door.transform);
        return (frame, body, door, dial, handle);
    }

    private static MeshRenderer CopyMesh(Transform source, Transform parent)
    {
        var copy = new GameObject(source.name);
        copy.transform.SetParent(parent, false);
        copy.transform.SetLocalPositionAndRotation(source.localPosition, source.localRotation);
        copy.transform.localScale = source.localScale;
        copy.AddComponent<MeshFilter>().sharedMesh = source.GetComponent<MeshFilter>().sharedMesh;
        var renderer = copy.AddComponent<MeshRenderer>();
        renderer.sharedMaterials = MaterialsFor(source);
        return renderer;
    }

    // ─── Mount ───────────────────────────────────────────────────────────────

    private static void BuildMount(Transform model)
    {
        var root = new GameObject("SafeMount");
        try
        {
            var parts = CopySafe(model, root.transform);

            var shell = new GameObject("Shell").transform;
            shell.SetParent(root.transform, false);
            float x0 = -W / 2f, x1 = W / 2f, z0 = -D / 2f, z1 = D / 2f, top = Feet + H;
            var boxes = new[]
            {
                AddBox(shell, "Floor", new Vector3(x0, 0f, z0), new Vector3(x1, Feet + Wall, z1)),
                AddBox(shell, "Roof", new Vector3(x0, top - Wall, z0), new Vector3(x1, top, z1)),
                AddBox(shell, "Left", new Vector3(x0, Feet + Wall, z0), new Vector3(x0 + Wall, top - Wall, z1)),
                AddBox(shell, "Right", new Vector3(x1 - Wall, Feet + Wall, z0), new Vector3(x1, top - Wall, z1)),
                AddBox(shell, "Back", new Vector3(x0 + Wall, Feet + Wall, z1 - Wall), new Vector3(x1 - Wall, top - Wall, z1)),
            };

            Bounds doorBounds = parts.Door.GetComponent<MeshFilter>().sharedMesh.bounds;
            var doorBox = parts.Door.gameObject.AddComponent<BoxCollider>();
            doorBox.center = doorBounds.center;
            doorBox.size = doorBounds.size;

            var spot = new GameObject("NoteSpot").transform;
            spot.SetParent(root.transform, false);
            spot.localPosition = NoteSpot;

            var netObj = root.AddComponent<NetworkObject>();
            var netSo = new SerializedObject(netObj);
            netSo.FindProperty("AutoObjectParentSync").boolValue = false;
            netSo.FindProperty("DontDestroyWithOwner").boolValue = true;
            netSo.ApplyModifiedPropertiesWithoutUndo();

            var mount = root.AddComponent<SafeMount>();
            var so = new SerializedObject(mount);
            SetArray(so.FindProperty("_shell"), boxes.Cast<Object>().ToArray());
            so.FindProperty("_door").objectReferenceValue = parts.Door.transform;
            so.FindProperty("_doorCollider").objectReferenceValue = doorBox;
            so.FindProperty("_handle").objectReferenceValue = parts.Handle.transform;
            so.FindProperty("_dial").objectReferenceValue = parts.Dial.transform;
            so.FindProperty("_noteSpot").objectReferenceValue = spot;
            so.FindProperty("_banknotePrefab").objectReferenceValue = AssetDatabase.LoadAssetAtPath<Banknote>(BanknotePrefabPath);
            SetArray(so.FindProperty("_outlineRenderers"), new Object[] { parts.Body, parts.Door, parts.Dial, parts.Handle });
            so.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(root, MountPrefabPath);
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }

    private static BoxCollider AddBox(Transform parent, string name, Vector3 min, Vector3 max)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var box = go.AddComponent<BoxCollider>();
        box.center = (min + max) * 0.5f;
        box.size = max - min;
        return box;
    }

    // ─── Item ────────────────────────────────────────────────────────────────

    private static void BuildItem(Transform model, Material hologram)
    {
        GameObject root = PrefabUtility.LoadPrefabContents(BigDonorPath);
        try
        {
            root.name = "Safe";
            root.transform.localScale = Vector3.one;
            SafeItem item = ReplaceDonor<SafeItem>(root);

            // Root at the safe's middle so the in-hand pose turns around what the player sees.
            var visual = new GameObject("Mesh").transform;
            visual.SetParent(root.transform, false);
            visual.localPosition = new Vector3(0f, -(Feet + H) * 0.5f, 0f);
            var parts = CopySafe(model, visual);
            Renderer[] renderers = { parts.Body, parts.Door, parts.Dial, parts.Handle };

            Bounds bounds = WholeBounds(parts.Frame, visual);
            var box = root.AddComponent<BoxCollider>();
            box.center = visual.localPosition + bounds.center;
            box.size = bounds.size;
            root.GetComponent<Rigidbody>().mass = 30f;

            var so = new SerializedObject(item);
            so.FindProperty("_visualRoot").objectReferenceValue = visual;
            so.FindProperty("_itemSize").intValue = (int)ItemSize.Big;
            so.FindProperty("_weightKg").floatValue = WeightKg;
            so.FindProperty("_isCanBeUsed").boolValue = true;
            so.FindProperty("_audio._useClip").intValue = (int)SFXType.None;
            so.FindProperty("_audio._pickupClip").intValue = (int)SFXType.BigMetalPickingUp0;
            // Hugged in front at waist height, door toward the carrier, low enough to see over.
            so.FindProperty("_holdOffset").vector3Value = new Vector3(0f, -0.72f, 0.78f);
            so.FindProperty("_carryEuler").vector3Value = Vector3.zero;
            so.FindProperty("_hologramMaterial").objectReferenceValue = hologram;
            so.FindProperty("_noFootingNotice").stringValue = "THE SAFE MUST BE BOLTED TO THE CARRIER.";
            so.FindProperty("_refusedNotice").stringValue = "THE SAFE DID NOT TAKE HOLD.";
            SerializedProperty placement = so.FindProperty("_placement");
            // Volume above the support, mount space (= the visual's space: the frame sits in both the same way),
            // its bottom lifted 4 cm off the floor.
            Vector3 center = bounds.center + Vector3.up * 0.02f;
            Vector3 size = bounds.size - new Vector3(0.02f, 0.04f, 0.02f);
            placement.FindPropertyRelative("_footprintCenter").vector3Value = center;
            placement.FindPropertyRelative("_footprintSize").vector3Value = size;
            placement.FindPropertyRelative("_cannonCenter").vector3Value = center;
            placement.FindPropertyRelative("_cannonSize").vector3Value = size;
            placement.FindPropertyRelative("_trainOnly").boolValue = true;
            placement.FindPropertyRelative("_probeCorners").boolValue = true;
            placement.FindPropertyRelative("_cornerInset").floatValue = 0.15f; // handle and dial stick out past the shell
            so.ApplyModifiedPropertiesWithoutUndo();

            SetupClipDetector(root, renderers, box);
            ClearSceneHash(root);
            PrefabUtility.SaveAsPrefabAsset(root, ItemPrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    /// <summary>Bounds of every mesh under <paramref name="frame"/> in <paramref name="space"/>'s local axes.</summary>
    private static Bounds WholeBounds(Transform frame, Transform space)
    {
        bool any = false;
        var result = new Bounds();
        foreach (MeshFilter mf in frame.GetComponentsInChildren<MeshFilter>())
        {
            Bounds b = mf.sharedMesh.bounds;
            Matrix4x4 m = space.worldToLocalMatrix * mf.transform.localToWorldMatrix;
            for (int i = 0; i < 8; i++)
            {
                Vector3 c = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                Vector3 p = m.MultiplyPoint3x4(c);
                if (!any) { result = new Bounds(p, Vector3.zero); any = true; }
                else result.Encapsulate(p);
            }
        }
        return result;
    }

    // ─── Banknote ────────────────────────────────────────────────────────────

    private static void BuildBanknote(Transform noteMesh)
    {
        GameObject root = PrefabUtility.LoadPrefabContents(SmallDonorPath);
        try
        {
            root.name = "Banknote";
            root.transform.localScale = Vector3.one;
            Banknote note = ReplaceDonor<Banknote>(root);

            var visual = new GameObject("Mesh").transform;
            visual.SetParent(root.transform, false);
            MeshRenderer renderer = CopyMesh(noteMesh, visual);
            // The FBX root carries a 180 deg Y turn: drop it so the face reads upright in hand (near edge = text bottom).
            renderer.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);

            var box = root.AddComponent<BoxCollider>();
            box.center = Vector3.zero;
            box.size = NoteCollider;
            root.GetComponent<Rigidbody>().mass = 0.2f;

            var so = new SerializedObject(note);
            so.FindProperty("_visualRoot").objectReferenceValue = visual;
            so.FindProperty("_itemSize").intValue = (int)ItemSize.Small;
            so.FindProperty("_weightKg").floatValue = 0.05f;
            so.FindProperty("_fuelCategory").intValue = (int)FuelCategory.Trash;
            // Small trash, like a cigarette pack.
            so.FindProperty("_fuelPressure").floatValue = 1.5f;
            so.FindProperty("_isCanBeUsed").boolValue = false;
            so.FindProperty("_audio._useClip").intValue = (int)SFXType.None;
            so.FindProperty("_audio._pickupClip").intValue = (int)SFXType.PaperPickingUp0;
            // Held up in view, face tilted to the eye (playtest: at 0.2/-0.2 it hung off the bottom-right edge).
            so.FindProperty("_holdOffset").vector3Value = new Vector3(0.1f, -0.1f, 0.42f);
            so.FindProperty("_holdRotationEuler").vector3Value = new Vector3(-55f, 0f, 0f);
            so.ApplyModifiedPropertiesWithoutUndo();

            SetupClipDetector(root, new Renderer[] { renderer }, box);
            ClearSceneHash(root);
            PrefabUtility.SaveAsPrefabAsset(root, BanknotePrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    // ─── Shared ──────────────────────────────────────────────────────────────

    /// <summary>Swaps the donor's item component for T (shared HeldItemBase fields copied), drops its colliders and children.</summary>
    private static T ReplaceDonor<T>(GameObject root) where T : HeldItemBase
    {
        HeldItemBase donor = root.GetComponent<HeldItemBase>();
        var item = root.AddComponent<T>();
        CopyMatchingProperties(donor, item);
        Object.DestroyImmediate(donor);
        foreach (Collider c in root.GetComponents<Collider>()) Object.DestroyImmediate(c);
        foreach (Transform child in root.transform.Cast<Transform>().ToArray()) Object.DestroyImmediate(child.gameObject);
        return item;
    }

    private static void SetupClipDetector(GameObject root, Renderer[] renderers, Collider box)
    {
        if (!root.TryGetComponent(out HeldItemClipDetector clipDetector)) return;
        var clip = new SerializedObject(clipDetector);
        SetArray(clip.FindProperty("_renderers"), renderers.Cast<Object>().ToArray());
        SetArray(clip.FindProperty("_checkColliders"), new Object[] { box });
        clip.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void ClearSceneHash(GameObject root)
    {
        var networkObject = new SerializedObject(root.GetComponent<NetworkObject>());
        networkObject.FindProperty("InScenePlacedSourceGlobalObjectIdHash").uintValue = 0;
        networkObject.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void Link()
    {
        var itemPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(ItemPrefabPath);
        var mountPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(MountPrefabPath);

        GameObject mountRoot = PrefabUtility.LoadPrefabContents(MountPrefabPath);
        try
        {
            var so = new SerializedObject(mountRoot.GetComponent<SafeMount>());
            so.FindProperty("_itemPrefab").objectReferenceValue = itemPrefab.GetComponent<NetworkObject>();
            so.ApplyModifiedPropertiesWithoutUndo();
            PrefabUtility.SaveAsPrefabAsset(mountRoot, MountPrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(mountRoot);
        }

        GameObject itemRoot = PrefabUtility.LoadPrefabContents(ItemPrefabPath);
        try
        {
            var so = new SerializedObject(itemRoot.GetComponent<SafeItem>());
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
            Debug.LogError($"[{nameof(SafePrefabBuilder)}] Missing {NetworkPrefabsPath}.");
            return;
        }
        foreach (string path in new[] { MountPrefabPath, ItemPrefabPath, BanknotePrefabPath })
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null || list.PrefabList.Any(p => p.Prefab == prefab)) continue;
            list.Add(new NetworkPrefab { Prefab = prefab });
        }
        EditorUtility.SetDirty(list);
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
