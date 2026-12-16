using Avgurenok.API;
using Avgurenok.Gameplay;
using System.Linq;
using Unity.Netcode;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Builds the Carrier loudspeaker from Models/Loudspeaker/Loudspeaker.fbx (single mesh on the FBX root, root turned
/// 180 deg; in mesh space the mic is at -Z, the horns at +Z, origin = floor center), idempotent:
///  • LoudspeakerMount.prefab: LoudspeakerMount, mesh with the mic toward the installer (-Z), box colliders on the base,
///    post and mic only (the horn head overhangs freely), HornPoint (middle horn mouth), MicPoint (capsule), operator
///    points (OperatorStand behind the mic, ViewAnchor at eye height, GripRight + ElbowHintRight: one hand on the push-to-talk box).
///  • Loudspeaker.prefab: the carried Big item (LoudspeakerItem, train or ground), from CoalBig.prefab's contents.
///  • Mat_Loud_* (PSX Lit from Mat_Pouch, point-filtered textures), prefabs in DefaultNetworkPrefabs.
/// Model source: AgentScripts/blender/loudspeaker_model.py (+ loudspeaker_export.py) ->
/// E:/Programs/3d/3d_Models/Loudspeaker/Loudspeaker.blend.
/// </summary>
public static class LoudspeakerPrefabBuilder
{
    private const string ModelFolder = "Assets/_AlexAvgurenok/Models/Loudspeaker";
    private const string ModelPath = ModelFolder + "/Loudspeaker.fbx";
    private const string MaterialFolder = "Assets/_AlexAvgurenok/Materials&Textures/Loudspeaker";
    private const string MaterialTemplatePath = "Assets/_AlexAvgurenok/Materials&Textures/Pouch/Mat_Pouch.mat";
    private const string HologramMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/HarpoonLauncher/Mat_PlacementHologram.mat";
    private const string BigDonorPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Fuel/CoalBig.prefab";
    public const string ItemPrefabPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Deployables/Loudspeaker.prefab";
    public const string MountPrefabPath = "Assets/_AlexAvgurenok/Prefabs/Interactables/Deployables/LoudspeakerMount.prefab";
    private const string NetworkPrefabsPath = "Assets/DefaultNetworkPrefabs.asset";

    // Mount space, mirrors loudspeaker_model.py P (block 0.34, flange 0.44, pole_top 1.56, mic (0, -0.30, 1.40) with
    // Blender -Y = mount -Z, horns at +Z): x across, y up, z toward the horns.
    private static readonly (Vector3 Center, Vector3 Size)[] BodyBoxes =
    {
        (new Vector3(0f, 0.185f, 0f), new Vector3(0.44f, 0.37f, 0.44f)),     // flange + steel block
        (new Vector3(0f, 0.97f, 0f), new Vector3(0.16f, 1.22f, 0.16f)),      // cast-iron post up to the cap
        (new Vector3(0f, 1.36f, -0.17f), new Vector3(0.12f, 0.22f, 0.30f)),  // gooseneck + mic capsule
    };
    private static readonly Vector3 MicPoint = new(0f, 1.40f, -0.30f);
    // Middle horn: throat (0, 1.68, 0.13), 0.42 long, pitched up 6 deg.
    private static readonly Vector3 HornPoint = new(0f, 1.72f, 0.55f);
    // Operator: feet behind the capsule facing the horns. The view sits at the body's own eye (standing camera ~1.36 m over
    // the feet, 0.02 m ahead): higher floated the first-person body (it follows the camera up to its max shift). 6 cm left
    // of the mic: the capsule sits right of center and the hand on the push-to-talk box shows below it.
    private static readonly Vector3 OperatorStand = new(-0.06f, 0f, -0.72f);
    private static readonly Vector3 ViewAnchor = new(-0.06f, 1.36f, -0.70f);
    private const float ViewPitchDown = 4f;
    // One hand: right wrist pose (hand bone) on the push-to-talk box under the capsule (box (0, 1.275, -0.29), button toward
    // the talker); the left arm hangs on its clip (both hands up read as strangling the mic). Elbow hint low and out.
    private static readonly Vector3 GripRight = new(0.05f, 1.22f, -0.38f);
    private static readonly Vector3 GripRightEuler = Vector3.zero;
    private static readonly Vector3 ElbowRight = new(0.32f, 0.90f, -0.70f);

    // Steel block base + cast-iron post (beacon 30, safe 55).
    private const float WeightKg = 40f;

    [MenuItem("IRON MAW/Items/Rebuild Loudspeaker")]
    public static void Rebuild()
    {
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
        if (model == null || !model.TryGetComponent(out MeshFilter _))
        {
            Debug.LogError($"[{nameof(LoudspeakerPrefabBuilder)}] {ModelPath} missing or not a single mesh on the root.");
            return;
        }
        var hologram = AssetDatabase.LoadAssetAtPath<Material>(HologramMaterialPath);
        if (hologram == null)
        {
            Debug.LogError($"[{nameof(LoudspeakerPrefabBuilder)}] Missing {HologramMaterialPath} (run Rebuild Harpoon Launcher once).");
            return;
        }

        System.IO.Directory.CreateDirectory(MaterialFolder);
        foreach (string p in new[] { ItemPrefabPath, MountPrefabPath })
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);

        Material[] materials = MaterialsFor(model.GetComponent<MeshRenderer>());
        BuildMount(model.transform, materials);
        BuildItem(model.transform, materials, hologram);
        Link();
        RegisterNetworkPrefabs();
        AssetDatabase.SaveAssets();
        Debug.Log($"[{nameof(LoudspeakerPrefabBuilder)}] Rebuilt {MountPrefabPath} and {ItemPrefabPath}.");
    }

    // ─── Materials ───────────────────────────────────────────────────────────

    /// <summary>FBX material M_X -> Mat_X (PSX Lit) with T_X.png, point-filtered.</summary>
    private static Material[] MaterialsFor(MeshRenderer renderer)
    {
        Material[] source = renderer.sharedMaterials;
        var template = AssetDatabase.LoadAssetAtPath<Material>(MaterialTemplatePath);
        if (template == null)
        {
            Debug.LogError($"[{nameof(LoudspeakerPrefabBuilder)}] Missing {MaterialTemplatePath}.");
            return source;
        }
        var result = new Material[source.Length];
        for (int i = 0; i < source.Length; i++)
            result[i] = EnsureMaterial(source[i] != null ? source[i].name.Replace("M_", "") : "Loud_Galv", template);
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
            // Tiny pixel-art textures: compression smears the nameplate rows and enamel chips.
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.SaveAndReimport();
        }
        var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath);
        if (texture == null) Debug.LogError($"[{nameof(LoudspeakerPrefabBuilder)}] Missing {texturePath}.");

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

    /// <summary>The mesh without the FBX root's 180 deg turn: mic to -Z (the installer), horns to +Z.</summary>
    private static MeshRenderer CopyMesh(Transform model, Transform parent, Material[] materials)
    {
        var copy = new GameObject("Loudspeaker");
        copy.transform.SetParent(parent, false);
        copy.AddComponent<MeshFilter>().sharedMesh = model.GetComponent<MeshFilter>().sharedMesh;
        var renderer = copy.AddComponent<MeshRenderer>();
        renderer.sharedMaterials = materials;
        return renderer;
    }

    // ─── Mount ───────────────────────────────────────────────────────────────

    private static void BuildMount(Transform model, Material[] materials)
    {
        var root = new GameObject("LoudspeakerMount");
        try
        {
            MeshRenderer mesh = CopyMesh(model, root.transform, materials);

            var bodyRoot = new GameObject("Body").transform;
            bodyRoot.SetParent(root.transform, false);
            var boxes = new Collider[BodyBoxes.Length];
            string[] names = { "Base", "Post", "Mic" };
            for (int i = 0; i < BodyBoxes.Length; i++)
            {
                var go = new GameObject(names[i]);
                go.transform.SetParent(bodyRoot, false);
                var box = go.AddComponent<BoxCollider>();
                box.center = BodyBoxes[i].Center;
                box.size = BodyBoxes[i].Size;
                boxes[i] = box;
            }

            Transform horn = AddPoint(root.transform, "HornPoint", HornPoint);
            Transform mic = AddPoint(root.transform, "MicPoint", MicPoint);
            Transform stand = AddPoint(root.transform, "OperatorStand", OperatorStand);
            Transform view = AddPoint(root.transform, "ViewAnchor", ViewAnchor);
            view.localRotation = Quaternion.Euler(ViewPitchDown, 0f, 0f);
            Transform gripRight = AddPoint(root.transform, "GripRight", GripRight);
            gripRight.localRotation = Quaternion.Euler(GripRightEuler);
            Transform elbowRight = AddPoint(root.transform, "ElbowHintRight", ElbowRight);

            var netObj = root.AddComponent<NetworkObject>();
            var netSo = new SerializedObject(netObj);
            netSo.FindProperty("AutoObjectParentSync").boolValue = false;
            netSo.FindProperty("DontDestroyWithOwner").boolValue = true;
            netSo.ApplyModifiedPropertiesWithoutUndo();

            var mount = root.AddComponent<LoudspeakerMount>();
            var so = new SerializedObject(mount);
            SetArray(so.FindProperty("_body"), boxes.Cast<Object>().ToArray());
            so.FindProperty("_hornPoint").objectReferenceValue = horn;
            so.FindProperty("_micPoint").objectReferenceValue = mic;
            so.FindProperty("_operatorStand").objectReferenceValue = stand;
            so.FindProperty("_viewAnchor").objectReferenceValue = view;
            so.FindProperty("_rightGrip").objectReferenceValue = gripRight;
            so.FindProperty("_rightElbowHint").objectReferenceValue = elbowRight;
            SetArray(so.FindProperty("_outlineRenderers"), new Object[] { mesh });
            so.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(root, MountPrefabPath);
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }

    private static Transform AddPoint(Transform parent, string name, Vector3 local)
    {
        var t = new GameObject(name).transform;
        t.SetParent(parent, false);
        t.localPosition = local;
        return t;
    }

    // ─── Item ────────────────────────────────────────────────────────────────

    private static void BuildItem(Transform model, Material[] materials, Material hologram)
    {
        GameObject root = PrefabUtility.LoadPrefabContents(BigDonorPath);
        try
        {
            root.name = "Loudspeaker";
            root.transform.localScale = Vector3.one;
            HeldItemBase donor = root.GetComponent<HeldItemBase>();
            var item = root.AddComponent<LoudspeakerItem>();
            CopyMatchingProperties(donor, item);
            Object.DestroyImmediate(donor);
            foreach (Collider c in root.GetComponents<Collider>()) Object.DestroyImmediate(c);
            foreach (Transform child in root.transform.Cast<Transform>().ToArray()) Object.DestroyImmediate(child.gameObject);

            // Root at the stand's middle so the in-hand pose turns around what the player sees.
            var visual = new GameObject("Mesh").transform;
            visual.SetParent(root.transform, false);
            MeshRenderer mesh = CopyMesh(model, visual, materials);
            Bounds bounds = mesh.GetComponent<MeshFilter>().sharedMesh.bounds;
            visual.localPosition = -bounds.center;

            // Post-width box along the whole height (the horn head would snag on every door frame).
            var box = root.AddComponent<BoxCollider>();
            box.center = Vector3.zero;
            box.size = new Vector3(0.44f, bounds.size.y, 0.44f);
            root.GetComponent<Rigidbody>().mass = 25f;

            var so = new SerializedObject(item);
            so.FindProperty("_visualRoot").objectReferenceValue = visual;
            so.FindProperty("_itemSize").intValue = (int)ItemSize.Big;
            so.FindProperty("_weightKg").floatValue = WeightKg;
            so.FindProperty("_isCanBeUsed").boolValue = true;
            so.FindProperty("_audio._useClip").intValue = (int)SFXType.None;
            so.FindProperty("_audio._pickupClip").intValue = (int)SFXType.LargeMetalItemPickingUp0;
            // Carried lying across the body like the beacon mast, at waist height, low enough to see over.
            so.FindProperty("_holdOffset").vector3Value = new Vector3(0f, -0.85f, 0.85f);
            so.FindProperty("_carryEuler").vector3Value = new Vector3(0f, 0f, 90f);
            so.FindProperty("_hologramMaterial").objectReferenceValue = hologram;
            so.FindProperty("_noFootingNotice").stringValue = "THE LOUDSPEAKER NEEDS FIRM, LEVEL FOOTING.";
            so.FindProperty("_refusedNotice").stringValue = "THE LOUDSPEAKER DID NOT TAKE HOLD.";
            SerializedProperty placement = so.FindProperty("_placement");
            // Lenient footprint like the beacon: the base block and the post above it, not the horn head (it overhangs
            // porch rails freely), centre support only. Mount space, lifted 2 cm off the floor.
            var center = new Vector3(0f, 0.95f, 0f);
            var size = new Vector3(0.44f, 1.82f, 0.44f);
            placement.FindPropertyRelative("_footprintCenter").vector3Value = center;
            placement.FindPropertyRelative("_footprintSize").vector3Value = size;
            placement.FindPropertyRelative("_cannonCenter").vector3Value = center;
            placement.FindPropertyRelative("_cannonSize").vector3Value = size;
            placement.FindPropertyRelative("_trainOnly").boolValue = false;
            placement.FindPropertyRelative("_probeCorners").boolValue = false;
            so.ApplyModifiedPropertiesWithoutUndo();

            if (root.TryGetComponent(out HeldItemClipDetector clipDetector))
            {
                var clip = new SerializedObject(clipDetector);
                SetArray(clip.FindProperty("_renderers"), new Object[] { mesh });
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

    // ─── Shared ──────────────────────────────────────────────────────────────

    private static void Link()
    {
        var itemPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(ItemPrefabPath);
        var mountPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(MountPrefabPath);

        GameObject mountRoot = PrefabUtility.LoadPrefabContents(MountPrefabPath);
        try
        {
            var so = new SerializedObject(mountRoot.GetComponent<LoudspeakerMount>());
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
            var so = new SerializedObject(itemRoot.GetComponent<LoudspeakerItem>());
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
            Debug.LogError($"[{nameof(LoudspeakerPrefabBuilder)}] Missing {NetworkPrefabsPath}.");
            return;
        }
        foreach (string path in new[] { MountPrefabPath, ItemPrefabPath })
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
