using Avgurenok.API;
using Avgurenok.Gameplay;
using System.Linq;
using Unity.Netcode;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Builds Consumable/CigarettePack.prefab and Consumable/Cigarette.prefab from Adrenalin.prefab's contents (NetworkObject,
/// rigidbody and train sync, dormancy, clip detection, frozen state), swaps in the item classes and meshes, and registers
/// both as network prefabs. The cigarette prefab carries the butt mesh too (Cigarette._isButt switches them).
/// Models: AgentScripts/blender/build_cigarettes.py -> Models/Cigarettes/*.fbx (+Z forward, pack front at -Z).
/// </summary>
public static class CigarettePrefabBuilder
{
    private const string DonorPrefabPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Consumable/Adrenalin.prefab";
    public const string PackPrefabPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Consumable/CigarettePack.prefab";
    public const string CigarettePrefabPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Consumable/Cigarette.prefab";
    private const string ModelDir = "Assets/_AlexAvgurenok/Models/Cigarettes/";
    /// <summary>Hand-tuned smoking animation (made by AgentScripts/SetupCigaretteActions.cs).</summary>
    private const string SmokeClipPath = "Assets/_AlexAvgurenok/Settings/Items/HeldActions/Cigarette_Smoke.asset";
    private const string TexturePath = ModelDir + "T_Cigarettes.png";
    private const string MaterialTemplatePath = "Assets/_AlexAvgurenok/Materials&Textures/Pouch/Mat_Pouch.mat";
    private const string MaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/Cigarettes/Mat_Cigarettes.mat";
    private const string EmberMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/Cigarettes/Mat_CigaretteEmber.mat";
    private const string SmokeTemplatePath = "Assets/_AlexAvgurenok/Materials&Textures/_Particles/Mat_BloodSplatter.mat";
    private const string SmokeMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/Cigarettes/Mat_CigaretteSmoke.mat";
    private const string NetworkPrefabsPath = "Assets/DefaultNetworkPrefabs.asset";

    private const float PackWeightKg = 0.05f;
    private const float CigaretteWeightKg = 0.02f;
    private const float TrashPressure = 1.5f;

    // In-hand poses (CameraRoot space for the root, then the mesh child's rest rotation on top).
    private static readonly Vector3 PackHoldOffset = new(0.02f, -0.06f, 0.4f);
    private static readonly Vector3 PackMeshEuler = new(-12f, 14f, 3f);
    private static readonly Vector3 CigaretteHoldOffset = new(0.1f, -0.13f, 0.36f);
    /// <summary>Between the fingers: tip ahead and to the left, a little raised.</summary>
    private static readonly Vector3 CigaretteMeshEuler = new(-4f, -50f, -8f);
    /// <summary>The tip stream sits just past the ember (model +Z).</summary>
    private const float TipPastEmber = 0.004f;

    [MenuItem("IRON MAW/Items/Rebuild Cigarettes")]
    public static void Rebuild()
    {
        Material material = EnsureMaterial();
        Material smokeMaterial = EnsureSmokeMaterial();
        Mesh pack = LoadMesh("CigarettePack", "Pack"), lid = LoadMesh("CigarettePack", "Lid");
        Mesh[] filters = { LoadMesh("CigarettePack", "Filter1"), LoadMesh("CigarettePack", "Filter2"), LoadMesh("CigarettePack", "Filter3") };
        Mesh cigarette = LoadMesh("Cigarette", "Cigarette"), ember = LoadMesh("Cigarette", "Ember"), burn = LoadMesh("Cigarette", "BurnRing");
        Mesh burnWide = LoadMesh("Cigarette", "BurnWide"), burnPaper = LoadMesh("Cigarette", "BurnPaper");
        Material emberMaterial = EnsureEmberMaterial(material);
        Mesh butt = LoadMesh("CigaretteButt", "CigaretteButt");
        if (material == null || smokeMaterial == null || pack == null || lid == null || filters.Any(f => f == null)
            || cigarette == null || ember == null || burn == null || burnWide == null || burnPaper == null || butt == null || emberMaterial == null)
        {
            Debug.LogError($"[{nameof(CigarettePrefabBuilder)}] Missing meshes in {ModelDir}, {MaterialPath} or {SmokeMaterialPath}.");
            return;
        }

        BuildCigarette(cigarette, ember, burn, burnWide, burnPaper, butt, material, emberMaterial, smokeMaterial);
        AssetDatabase.SaveAssets();
        var cigarettePrefab = AssetDatabase.LoadAssetAtPath<Cigarette>(CigarettePrefabPath);
        BuildPack(pack, lid, filters, material, cigarettePrefab);
        RegisterNetworkPrefab(CigarettePrefabPath);
        RegisterNetworkPrefab(PackPrefabPath);
        AssetDatabase.SaveAssets();
        Debug.Log($"[{nameof(CigarettePrefabBuilder)}] Rebuilt {PackPrefabPath} and {CigarettePrefabPath}.");
    }

    private static Mesh LoadMesh(string file, string mesh) =>
        AssetDatabase.LoadAllAssetsAtPath(ModelDir + file + ".fbx").OfType<Mesh>().FirstOrDefault(m => m.name == mesh);

    /// <summary>Node position of a mesh object inside its FBX (the lid's hinge, the ember's tip).</summary>
    private static Vector3 NodePosition(string file, string node)
    {
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelDir + file + ".fbx");
        Transform t = model != null ? model.GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == node) : null;
        if (t == null) Debug.LogError($"[{nameof(CigarettePrefabBuilder)}] No node {node} in {file}.fbx.");
        return t != null ? t.localPosition : Vector3.zero;
    }

    private static Material EnsureMaterial()
    {
        var importer = AssetImporter.GetAtPath(TexturePath) as TextureImporter;
        if (importer != null && (importer.filterMode != FilterMode.Point || importer.mipmapEnabled))
        {
            importer.filterMode = FilterMode.Point;
            importer.mipmapEnabled = false;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.SaveAndReimport();
        }
        var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(TexturePath);

        var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
        if (material == null)
        {
            var template = AssetDatabase.LoadAssetAtPath<Material>(MaterialTemplatePath);
            if (template == null || texture == null) return null;
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(MaterialPath)!);
            material = new Material(template) { name = "Mat_Cigarettes" };
            AssetDatabase.CreateAsset(material, MaterialPath);
        }
        if (texture != null && material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", texture);
        if (texture != null && material.HasProperty("_MainTex")) material.SetTexture("_MainTex", texture);
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", Color.white);
        EditorUtility.SetDirty(material);
        return material;
    }

    /// <summary>Mat_Cigarettes, unlit: the ember and the burning paper edge glow in a dark car.</summary>
    private static Material EnsureEmberMaterial(Material lit)
    {
        if (lit == null) return null;
        var material = AssetDatabase.LoadAssetAtPath<Material>(EmberMaterialPath);
        if (material == null)
        {
            material = new Material(lit) { name = "Mat_CigaretteEmber" };
            AssetDatabase.CreateAsset(material, EmberMaterialPath);
        }
        else material.CopyPropertiesFromMaterial(lit);
        material.SetFloat("_Unlit", 1f);
        material.EnableKeyword("_PSX_UNLIT");
        EditorUtility.SetDirty(material);
        return material;
    }

    /// <summary>The blood splatter's PSX particle material, unlit: lit smoke vanishes in the dark cars.</summary>
    private static Material EnsureSmokeMaterial()
    {
        var material = AssetDatabase.LoadAssetAtPath<Material>(SmokeMaterialPath);
        if (material == null)
        {
            var template = AssetDatabase.LoadAssetAtPath<Material>(SmokeTemplatePath);
            if (template == null) return null;
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(SmokeMaterialPath)!);
            material = new Material(template) { name = "Mat_CigaretteSmoke" };
            AssetDatabase.CreateAsset(material, SmokeMaterialPath);
        }
        material.SetFloat("_Unlit", 1f);
        material.EnableKeyword("_PSX_UNLIT");
        EditorUtility.SetDirty(material);
        return material;
    }

    private static void BuildCigarette(Mesh cigaretteMesh, Mesh emberMesh, Mesh burnMesh, Mesh burnWideMesh, Mesh burnPaperMesh,
        Mesh buttMesh, Material material,
        Material emberMaterial, Material smokeMaterial)
    {
        GameObject root = LoadDonor("Cigarette", CigarettePrefabPath, out SerializedObject so, typeof(Cigarette), out Component item);
        try
        {
            var smoke = root.AddComponent<CigaretteSmokeFx>();

            var visual = new GameObject("Mesh").transform;
            visual.SetParent(root.transform, false);
            var held = new GameObject("Cigarette").transform;
            held.SetParent(visual, false);
            held.localRotation = Quaternion.Euler(CigaretteMeshEuler);

            var lit = new GameObject("Lit").transform;
            lit.SetParent(held, false);
            MeshRenderer body = AddMesh(lit, "CigaretteMesh", cigaretteMesh, material);
            Vector3 emberAt = NodePosition("Cigarette", "Ember");
            MeshRenderer ember = AddMesh(lit, "Ember", emberMesh, emberMaterial);
            ember.transform.localPosition = emberAt;
            ember.shadowCastingMode = ShadowCastingMode.Off;
            MeshRenderer burnRing = AddMesh(lit, "BurnRing", burnMesh, emberMaterial);
            burnRing.transform.localPosition = NodePosition("Cigarette", "BurnRing");
            burnRing.shadowCastingMode = ShadowCastingMode.Off;
            MeshRenderer burnWide = AddMesh(lit, "BurnWide", burnWideMesh, emberMaterial);
            burnWide.transform.localPosition = NodePosition("Cigarette", "BurnWide");
            burnWide.shadowCastingMode = ShadowCastingMode.Off;
            burnWide.enabled = false;
            MeshRenderer burnPaper = AddMesh(lit, "BurnPaper", burnPaperMesh, material);
            burnPaper.transform.localPosition = NodePosition("Cigarette", "BurnPaper");
            Transform tip = AddEmpty(lit, "SmokeTip", emberAt + Vector3.forward * TipPastEmber);
            AddEmpty(held, "HandGrip", Vector3.zero);

            MeshRenderer butt = AddMesh(held, "Butt", buttMesh, material);
            butt.gameObject.SetActive(false);

            Bounds bounds = cigaretteMesh.bounds;
            var box = root.AddComponent<BoxCollider>();
            box.center = Quaternion.Euler(CigaretteMeshEuler) * bounds.center;
            box.size = new Vector3(0.03f, 0.03f, bounds.size.z);

            root.GetComponent<Rigidbody>().mass = CigaretteWeightKg;
            SetCommon(so, visual, CigaretteWeightKg, CigaretteHoldOffset);
            var smokeClip = AssetDatabase.LoadAssetAtPath<HeldActionClipSO>(SmokeClipPath);
            if (smokeClip == null) Debug.LogError($"[CigarettePrefabBuilder] No smoking clip at {SmokeClipPath}.");
            so.FindProperty("_smokeClip").objectReferenceValue = smokeClip;
            so.FindProperty("_smoke").objectReferenceValue = smoke;
            so.FindProperty("_cigaretteVisual").objectReferenceValue = lit.gameObject;
            so.FindProperty("_buttVisual").objectReferenceValue = butt.gameObject;
            so.FindProperty("_ember").objectReferenceValue = ember;
            so.FindProperty("_burnRing").objectReferenceValue = burnRing;
            so.FindProperty("_burnWide").objectReferenceValue = burnWide;
            so.FindProperty("_burnPaper").objectReferenceValue = burnPaper;
            so.ApplyModifiedPropertiesWithoutUndo();

            var smokeSo = new SerializedObject(smoke);
            smokeSo.FindProperty("_profile").objectReferenceValue = SmokePuffProfileAssets.EnsureCigarette(smokeMaterial);
            smokeSo.FindProperty("_tip").objectReferenceValue = tip;
            smokeSo.ApplyModifiedPropertiesWithoutUndo();

            FinishDonor(root, box, body, ember, burnRing, burnWide, burnPaper, butt);
            PrefabUtility.SaveAsPrefabAsset(root, CigarettePrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    private static void BuildPack(Mesh packMesh, Mesh lidMesh, Mesh[] filterMeshes, Material material, Cigarette cigarettePrefab)
    {
        GameObject root = LoadDonor("CigarettePack", PackPrefabPath, out SerializedObject so, typeof(CigarettePack), out Component item);
        try
        {
            var visual = new GameObject("Mesh").transform;
            visual.SetParent(root.transform, false);
            var held = new GameObject("Pack").transform;
            held.SetParent(visual, false);
            held.localRotation = Quaternion.Euler(PackMeshEuler);

            MeshRenderer body = AddMesh(held, "PackMesh", packMesh, material);
            MeshRenderer lid = AddMesh(held, "Lid", lidMesh, material);
            lid.transform.localPosition = NodePosition("CigarettePack", "Lid");
            var filters = new GameObject[filterMeshes.Length];
            for (int i = 0; i < filterMeshes.Length; i++)
            {
                string name = "Filter" + (i + 1);
                MeshRenderer filter = AddMesh(held, name, filterMeshes[i], material);
                filter.transform.localPosition = NodePosition("CigarettePack", name);
                filter.shadowCastingMode = ShadowCastingMode.Off;
                filters[i] = filter.gameObject;
            }
            // Grip frame faces out of the label: an observed body holds the pack front-out (PlayerBodyAnimator aims grip +Z).
            AddEmpty(held, "HandGrip", new Vector3(0f, -0.02f, 0f)).localRotation = Quaternion.Euler(0f, 180f, 0f);

            Bounds bounds = packMesh.bounds;
            var box = root.AddComponent<BoxCollider>();
            box.center = Quaternion.Euler(PackMeshEuler) * bounds.center;
            box.size = bounds.size;

            root.GetComponent<Rigidbody>().mass = PackWeightKg;
            SetCommon(so, visual, PackWeightKg, PackHoldOffset);
            so.FindProperty("_cigarettePrefab").objectReferenceValue = cigarettePrefab;
            so.FindProperty("_lid").objectReferenceValue = lid.transform;
            SerializedProperty array = so.FindProperty("_filters");
            array.arraySize = filters.Length;
            for (int i = 0; i < filters.Length; i++) array.GetArrayElementAtIndex(i).objectReferenceValue = filters[i];
            so.ApplyModifiedPropertiesWithoutUndo();

            FinishDonor(root, box, body, lid);
            PrefabUtility.SaveAsPrefabAsset(root, PackPrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    /// <summary>
    /// Donor contents with the Adrenalin parts swapped for <paramref name="itemType"/> (HeldItemBase fields copied). Values
    /// tuned by hand on the existing prefab (sounds, volumes, timings) win over the donor's; the builder then sets only
    /// what it owns. References into the old prefab's own children are skipped (the builder rewires them).
    /// </summary>
    private static GameObject LoadDonor(string name, string prefabPath, out SerializedObject so, System.Type itemType, out Component item)
    {
        GameObject root = PrefabUtility.LoadPrefabContents(DonorPrefabPath);
        root.name = name;
        root.transform.localPosition = Vector3.zero;
        root.transform.localRotation = Quaternion.identity;
        root.transform.localScale = Vector3.one;

        HeldItemBase donor = root.GetComponent<HeldItemBase>();
        item = root.AddComponent(itemType);
        CopyMatchingProperties(donor, item);
        Object.DestroyImmediate(donor);
        var existing = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
        Component previous = existing != null ? existing.GetComponent(itemType) : null;
        if (previous != null) CopyMatchingProperties(previous, item, skipReferencesInto: prefabPath);
        foreach (Collider c in root.GetComponents<Collider>()) Object.DestroyImmediate(c);
        foreach (Transform child in root.transform.Cast<Transform>().ToArray()) Object.DestroyImmediate(child.gameObject);

        so = new SerializedObject(item);
        return root;
    }

    private static void SetCommon(SerializedObject so, Transform visual, float weightKg, Vector3 holdOffset)
    {
        so.FindProperty("_visualRoot").objectReferenceValue = visual;
        so.FindProperty("_itemSize").intValue = (int)ItemSize.Small;
        so.FindProperty("_weightKg").floatValue = weightKg;
        so.FindProperty("_isCanBeUsed").boolValue = true;
        so.FindProperty("_useSoundOnRelease").boolValue = false;
        so.FindProperty("_holdOffset").vector3Value = holdOffset;
        so.FindProperty("_fuelCategory").intValue = (int)FuelCategory.Trash;
        so.FindProperty("_fuelPressure").floatValue = TrashPressure;
    }

    private static void FinishDonor(GameObject root, BoxCollider box, params Renderer[] renderers)
    {
        HeldItemClipDetector clipDetector = root.GetComponent<HeldItemClipDetector>();
        if (clipDetector != null)
        {
            var clip = new SerializedObject(clipDetector);
            SerializedProperty r = clip.FindProperty("_renderers");
            r.arraySize = renderers.Length;
            for (int i = 0; i < renderers.Length; i++) r.GetArrayElementAtIndex(i).objectReferenceValue = renderers[i];
            SerializedProperty c = clip.FindProperty("_checkColliders");
            c.arraySize = 1;
            c.GetArrayElementAtIndex(0).objectReferenceValue = box;
            clip.FindProperty("_checkPoints").arraySize = 0; // donor points died with its children
            clip.ApplyModifiedPropertiesWithoutUndo();
        }

        var networkObject = new SerializedObject(root.GetComponent<NetworkObject>());
        networkObject.FindProperty("InScenePlacedSourceGlobalObjectIdHash").uintValue = 0;
        networkObject.ApplyModifiedPropertiesWithoutUndo();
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

    /// <summary>
    /// Copies every serialized field the two components share by path. <paramref name="skipReferencesInto"/>: leave
    /// object references that point into that asset (the old prefab's own children) alone.
    /// </summary>
    private static void CopyMatchingProperties(Object from, Object to, string skipReferencesInto = null)
    {
        var src = new SerializedObject(from);
        var dst = new SerializedObject(to);
        SerializedProperty it = src.GetIterator();
        for (bool enter = true; it.NextVisible(enter); enter = false)
        {
            if (it.propertyPath == "m_Script") continue;
            if (skipReferencesInto != null && it.propertyType == SerializedPropertyType.ObjectReference
                && it.objectReferenceValue != null && AssetDatabase.GetAssetPath(it.objectReferenceValue) == skipReferencesInto)
                continue;
            if (dst.FindProperty(it.propertyPath) != null) dst.CopyFromSerializedProperty(it);
        }
        dst.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void RegisterNetworkPrefab(string path)
    {
        var list = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(NetworkPrefabsPath);
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (list == null || prefab == null)
        {
            Debug.LogError($"[{nameof(CigarettePrefabBuilder)}] Can't register {path} in {NetworkPrefabsPath}.");
            return;
        }
        if (list.PrefabList.Any(p => p.Prefab == prefab)) return;
        list.Add(new NetworkPrefab { Prefab = prefab });
        EditorUtility.SetDirty(list);
    }
}
