using Avgurenok.API;
using Avgurenok.Gameplay;
using System.Linq;
using Unity.Netcode;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Builds the harpoon launcher from Harpoon_Launcher.fbx, idempotent:
///  • HarpoonLauncherMount.prefab: installed furniture. Root at the support point; Launcher_Base static; YawPivot
///    (rotating part) and PitchPivot (cannon, harpoon, operator view, grips) on the FBX pivot.
///  • HarpoonLauncher.prefab: the carried Big item, from CoalBig.prefab's contents (net flags, sync, dormancy, frost,
///    audio). Root on the cannon pivot so the in-hand pose rotates around what the player sees.
///  • Mat_PlacementHologram.mat (URP Unlit, transparent), both prefabs in DefaultNetworkPrefabs, and a
///    StationOperatorController on Player.prefab's [Interaction].
/// Rerun after any model change.
/// </summary>
public static class HarpoonLauncherPrefabBuilder
{
    private const string ModelPath = "Assets/_AlexAvgurenok/Models/HarpoonLauncher/Harpoon_Launcher.fbx";
    private const string DonorPrefabPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Fuel/CoalBig.prefab";
    public const string ItemPrefabPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Instruments/HarpoonLauncher.prefab";
    public const string MountPrefabPath = "Assets/_AlexAvgurenok/Prefabs/Interactable/HarpoonLauncherMount.prefab";
    private const string HologramMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/HarpoonLauncher/Mat_PlacementHologram.mat";
    private const string PlayerPrefabPath = "Assets/_AlexAvgurenok/Prefabs/Player.prefab";
    private const string NetworkPrefabsPath = "Assets/DefaultNetworkPrefabs.asset";
    // The heaviest item in the game: ItemWeightRules.HeavyKg.
    private const float WeightKg = 60f;
    private const string RopeSettingsPath = "Assets/_AlexAvgurenok/Settings/Items/HarpoonRopeSettings.asset";
    private const string RopeMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/HarpoonLauncher/Mat_HarpoonRope.mat";
    private const string LocomotivePrefabPath = "Assets/_AlexAvgurenok/Prefabs/Locomotive.prefab";
    private const string LauncherRopeEndName = "Harpoon_launcher_rope_attachment_ROOT";
    private const string ProjectileRopeEndName = "Harpun_projectile_rope_attachment_ROOT";

    private static int HitLayers => LayerMask.GetMask("Default", "TransparentFX", "Water", "Train", "Railroad", "POI", "DefaultPlayer", "Creature", "WorldItem");
    private static int BodyBlockingLayers => LayerMask.GetMask("Default", "TransparentFX", "Water", "Train", "Railroad", "POI", "DefaultPlayer", "WorldItem");
    private static int BodyFloorLayers => LayerMask.GetMask("Default", "TransparentFX", "Train", "Railroad", "POI");

    private const string BaseName = "Launcher_Base";
    private const string RotatingName = "Launcher_Base_Rotating_Part";
    private const string CannonName = "Launcher_Cannon";
    private const string ProjectileName = "Harpoon_Projectile";

    // Operator rig in PitchPivot space, measured on the model: the tiller runs back from z -0.64 and bends down to
    // (0, -0.19, -1.3). The view sits behind the breech just above the sight rail (rail top ~ +0.3).
    private static readonly Vector3 ViewLocal = new(0f, 0.38f, -1.35f);
    private static readonly Vector3 LeftGripLocal = new(-0.025f, -0.06f, -1.16f);
    private static readonly Vector3 RightGripLocal = new(0.025f, -0.15f, -1.26f);

    // Mount cannon collider along the barrel (PitchPivot z): breech block to muzzle, no tiller, no harpoon.
    private static readonly Vector2 CannonColliderZ = new(-0.62f, 0.72f);

    [MenuItem("IRON MAW/Items/Rebuild Harpoon Launcher")]
    public static void Rebuild()
    {
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
        if (model == null)
        {
            Debug.LogError($"[HarpoonLauncherPrefabBuilder] Missing {ModelPath}.");
            return;
        }
        string[] parts = { BaseName, RotatingName, CannonName, ProjectileName };
        foreach (string part in parts)
            if (model.transform.Find(part) == null)
            {
                Debug.LogError($"[HarpoonLauncherPrefabBuilder] {ModelPath} has no '{part}' child.");
                return;
            }

        // FBX origin → floor under the column (the base mesh reaches below the origin).
        float floorOffset = -MeshBottom(model.transform.Find(BaseName));
        Material hologram = BuildHologramMaterial();

        BuildMount(model.transform, floorOffset, BuildRopeMaterial(), FindSfxMixerGroup());
        BuildItem(model.transform, hologram);
        LinkMountToItem();
        RegisterNetworkPrefabs();
        AddOperatorToPlayer();
        AssetDatabase.SaveAssets();
        Debug.Log($"[HarpoonLauncherPrefabBuilder] Rebuilt {MountPrefabPath} and {ItemPrefabPath}.");
    }

    // ─── Mount ───────────────────────────────────────────────────────────────

    private static void BuildMount(Transform model, float floorOffset, Material ropeMaterial, UnityEngine.Audio.AudioMixerGroup sfxGroup)
    {
        var root = new GameObject("HarpoonLauncherMount");
        try
        {
            Vector3 pivot = model.Find(CannonName).localPosition + Vector3.up * floorOffset;

            Transform baseMesh = CopyPart(model.Find(BaseName), root.transform, model.Find(BaseName).localPosition + Vector3.up * floorOffset);
            AddBox(baseMesh.gameObject);

            var yaw = new GameObject("YawPivot").transform;
            yaw.SetParent(root.transform, false);
            yaw.localPosition = pivot;
            AddBox(CopyPart(model.Find(RotatingName), yaw, Vector3.zero).gameObject);

            var pitch = new GameObject("PitchPivot").transform;
            pitch.SetParent(yaw, false);
            // Barrel only: the tiller behind the breech is a thin rod, a box over it blocks the roof.
            AddBox(CopyPart(model.Find(CannonName), pitch, Vector3.zero).gameObject, CannonColliderZ);
            Transform projectile = CopyPart(model.Find(ProjectileName), pitch, Vector3.zero);
            Transform launcherRopeEnd = pitch.Find($"{CannonName}/{LauncherRopeEndName}");
            Transform ropeGuide = AddEmpty(pitch.Find(CannonName), "RopeGuide_Muzzle",
                new Vector3(launcherRopeEnd.localPosition.x, launcherRopeEnd.localPosition.y, MuzzleZ(model.Find(CannonName))));
            Transform projectileRopeEnd = projectile.Find(ProjectileRopeEndName);

            var ropeObject = new GameObject("Rope");
            ropeObject.transform.SetParent(root.transform, false);
            var line = ropeObject.AddComponent<LineRenderer>();
            line.sharedMaterial = ropeMaterial;
            line.widthMultiplier = 0.05f;
            line.numCapVertices = 0;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.useWorldSpace = true;
            line.enabled = false;
            var rope = ropeObject.AddComponent<HarpoonRope>();
            var ropeCollider = ropeObject.AddComponent<HarpoonRopeCollider>();

            AudioSource turnSource = AddLoopSource(yaw, "Audio_Turn", sfxGroup);
            AudioSource reelSource = AddLoopSource(pitch, "Audio_Reel", sfxGroup);

            Transform view = AddEmpty(pitch, "ViewAnchor", ViewLocal);
            Transform leftGrip = AddEmpty(pitch, "GripLeft", LeftGripLocal);
            Transform rightGrip = AddEmpty(pitch, "GripRight", RightGripLocal);

            var netObj = root.AddComponent<NetworkObject>();
            var mount = root.AddComponent<HarpoonLauncherMount>();
            var netSo = new SerializedObject(netObj);
            netSo.FindProperty("AutoObjectParentSync").boolValue = false;
            netSo.FindProperty("DontDestroyWithOwner").boolValue = true;
            netSo.ApplyModifiedPropertiesWithoutUndo();

            var so = new SerializedObject(mount);
            so.FindProperty("_yawPivot").objectReferenceValue = yaw;
            so.FindProperty("_pitchPivot").objectReferenceValue = pitch;
            so.FindProperty("_viewAnchor").objectReferenceValue = view;
            so.FindProperty("_leftGrip").objectReferenceValue = leftGrip;
            so.FindProperty("_rightGrip").objectReferenceValue = rightGrip;
            so.FindProperty("_projectile").objectReferenceValue = projectile;
            so.FindProperty("_launcherRopeEnd").objectReferenceValue = launcherRopeEnd;
            so.FindProperty("_ropeGuide").objectReferenceValue = ropeGuide;
            so.FindProperty("_projectileRopeEnd").objectReferenceValue = projectileRopeEnd;
            so.FindProperty("_rope").objectReferenceValue = rope;
            so.FindProperty("_ropeCollider").objectReferenceValue = ropeCollider;
            so.FindProperty("_ropeSettings").objectReferenceValue = LoadOrCreateRopeSettings();
            so.FindProperty("_audio._turnSource").objectReferenceValue = turnSource;
            so.FindProperty("_audio._reelSource").objectReferenceValue = reelSource;
            so.FindProperty("_hitLayers").intValue = HitLayers;
            so.FindProperty("_assistLayers").intValue = LayerMask.GetMask("DefaultPlayer", "Creature", "WorldItem");
            so.FindProperty("_bodyBlockingLayers").intValue = BodyBlockingLayers;
            so.FindProperty("_bodyFloorLayers").intValue = BodyFloorLayers;
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            SerializedProperty outline = so.FindProperty("_outlineRenderers");
            outline.arraySize = renderers.Length;
            for (int i = 0; i < renderers.Length; i++) outline.GetArrayElementAtIndex(i).objectReferenceValue = renderers[i];
            so.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(root, MountPrefabPath);
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }

    // ─── Item ────────────────────────────────────────────────────────────────

    private static void BuildItem(Transform model, Material hologram)
    {
        GameObject root = PrefabUtility.LoadPrefabContents(DonorPrefabPath);
        try
        {
            root.name = "HarpoonLauncher";
            root.transform.localScale = Vector3.one;

            HeldItemBase donor = root.GetComponent<HeldItemBase>();
            var item = root.AddComponent<HarpoonLauncherItem>();
            CopyMatchingProperties(donor, item);
            Object.DestroyImmediate(donor);

            foreach (Collider c in root.GetComponents<Collider>()) Object.DestroyImmediate(c);
            foreach (Transform child in root.transform.Cast<Transform>().ToArray()) Object.DestroyImmediate(child.gameObject);

            // Root on the cannon pivot: every part keeps its FBX offset from it.
            Vector3 pivot = model.Find(CannonName).localPosition;
            var visual = new GameObject("Mesh").transform;
            visual.SetParent(root.transform, false);
            foreach (string part in new[] { BaseName, RotatingName, CannonName, ProjectileName })
                CopyPart(model.Find(part), visual, model.Find(part).localPosition - pivot);

            BoxCollider[] boxes = visual.GetComponentsInChildren<MeshFilter>()
                .Where(f => f.name != ProjectileName)
                .Select(f => AddBoxOnRoot(root, f))
                .ToArray();

            root.GetComponent<Rigidbody>().mass = 30f;

            var so = new SerializedObject(item);
            so.FindProperty("_visualRoot").objectReferenceValue = visual;
            so.FindProperty("_itemSize").intValue = (int)ItemSize.Big;
            so.FindProperty("_weightKg").floatValue = WeightKg;
            so.FindProperty("_isCanBeUsed").boolValue = true;
            so.FindProperty("_audio._useClip").intValue = (int)SFXType.None;
            so.FindProperty("_holdOffset").vector3Value = new Vector3(0.34f, -0.62f, 0.32f);
            so.FindProperty("_hologramMaterial").objectReferenceValue = hologram;
            so.ApplyModifiedPropertiesWithoutUndo();

            var clip = new SerializedObject(root.GetComponent<HeldItemClipDetector>());
            Renderer[] renderers = visual.GetComponentsInChildren<Renderer>(true);
            SerializedProperty clipRenderers = clip.FindProperty("_renderers");
            clipRenderers.arraySize = renderers.Length;
            for (int i = 0; i < renderers.Length; i++) clipRenderers.GetArrayElementAtIndex(i).objectReferenceValue = renderers[i];
            SerializedProperty clipColliders = clip.FindProperty("_checkColliders");
            clipColliders.arraySize = boxes.Length;
            for (int i = 0; i < boxes.Length; i++) clipColliders.GetArrayElementAtIndex(i).objectReferenceValue = boxes[i];
            clip.ApplyModifiedPropertiesWithoutUndo();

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

    private static void LinkMountToItem()
    {
        var mountPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(MountPrefabPath);
        var itemPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(ItemPrefabPath);

        GameObject mountRoot = PrefabUtility.LoadPrefabContents(MountPrefabPath);
        try
        {
            var so = new SerializedObject(mountRoot.GetComponent<HarpoonLauncherMount>());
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
            var so = new SerializedObject(itemRoot.GetComponent<HarpoonLauncherItem>());
            so.FindProperty("_mountPrefab").objectReferenceValue = mountPrefab.GetComponent<NetworkObject>();
            so.ApplyModifiedPropertiesWithoutUndo();
            PrefabUtility.SaveAsPrefabAsset(itemRoot, ItemPrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(itemRoot);
        }
    }

    // ─── Player ──────────────────────────────────────────────────────────────

    private static void AddOperatorToPlayer()
    {
        GameObject root = PrefabUtility.LoadPrefabContents(PlayerPrefabPath);
        try
        {
            Transform interaction = root.transform.Find("[Interaction]");
            if (interaction == null)
            {
                Debug.LogError("[HarpoonLauncherPrefabBuilder] Player.prefab has no [Interaction] child.");
                return;
            }
            if (!interaction.TryGetComponent(out StationOperatorController station))
                station = interaction.gameObject.AddComponent<StationOperatorController>();

            var so = new SerializedObject(station);
            so.FindProperty("_blockingLayers").intValue =
                LayerMask.GetMask("Default", "TransparentFX", "Water", "Train", "Railroad", "POI", "DefaultPlayer");
            so.FindProperty("_floorLayers").intValue = LayerMask.GetMask("Default", "TransparentFX", "Train", "Railroad", "POI");
            // Tuning lives in code defaults; values already on the prefab would shadow them.
            so.FindProperty("_bodyRadius").floatValue = 0.18f;
            so.FindProperty("_stepHeight").floatValue = 0.55f;
            so.FindProperty("_floorProbeDepth").floatValue = 0.35f;
            so.ApplyModifiedPropertiesWithoutUndo();

            if (!interaction.TryGetComponent(out PlayerHarpoonTether tether))
                tether = interaction.gameObject.AddComponent<PlayerHarpoonTether>();

            var container = new SerializedObject(root.GetComponent<PlayerComponentsContainer>());
            container.FindProperty("_stationOperator").objectReferenceValue = station;
            container.FindProperty("_harpoonTether").objectReferenceValue = tether;
            container.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(root, PlayerPrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    // ─── Assets ──────────────────────────────────────────────────────────────

    private static Material BuildHologramMaterial()
    {
        var material = AssetDatabase.LoadAssetAtPath<Material>(HologramMaterialPath);
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
        {
            Debug.LogError("[HarpoonLauncherPrefabBuilder] URP Unlit shader not found.");
            return material;
        }
        if (material == null)
        {
            material = new Material(shader) { name = "Mat_PlacementHologram" };
            AssetDatabase.CreateAsset(material, HologramMaterialPath);
        }
        material.shader = shader;

        // Transparent, alpha blended, no depth write, both faces: a ghost, not a solid.
        material.SetFloat("_Surface", 1f);
        material.SetFloat("_Blend", 0f);
        material.SetFloat("_Cull", (float)CullMode.Off);
        material.SetFloat("_ZWrite", 0f);
        material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        material.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
        material.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
        material.SetColor("_BaseColor", new Color(0.35f, 1f, 0.45f, 0.4f));
        material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        material.SetOverrideTag("RenderType", "Transparent");
        material.renderQueue = (int)RenderQueue.Transparent;
        EditorUtility.SetDirty(material);
        return material;
    }

    /// <summary>Created once with the walkable rope OFF; the builder never overwrites the toggle afterwards.</summary>
    private static HarpoonRopeSettingsSO LoadOrCreateRopeSettings()
    {
        var settings = AssetDatabase.LoadAssetAtPath<HarpoonRopeSettingsSO>(RopeSettingsPath);
        if (settings != null) return settings;
        settings = ScriptableObject.CreateInstance<HarpoonRopeSettingsSO>();
        AssetDatabase.CreateAsset(settings, RopeSettingsPath);
        return settings;
    }

    [MenuItem("IRON MAW/Items/Walkable Harpoon Rope (Experimental)")]
    private static void ToggleWalkableRope()
    {
        HarpoonRopeSettingsSO settings = LoadOrCreateRopeSettings();
        settings.EditorSetWalkable(!settings.WalkableRope);
        EditorUtility.SetDirty(settings);
        AssetDatabase.SaveAssets();
        Debug.Log($"[HarpoonLauncherPrefabBuilder] Walkable harpoon rope: {(settings.WalkableRope ? "ON (experimental)" : "OFF")}.");
    }

    [MenuItem("IRON MAW/Items/Walkable Harpoon Rope (Experimental)", validate = true)]
    private static bool ToggleWalkableRopeValidate()
    {
        var settings = AssetDatabase.LoadAssetAtPath<HarpoonRopeSettingsSO>(RopeSettingsPath);
        Menu.SetChecked("IRON MAW/Items/Walkable Harpoon Rope (Experimental)", settings != null && settings.WalkableRope);
        return true;
    }

    private static Material BuildRopeMaterial()
    {
        var material = AssetDatabase.LoadAssetAtPath<Material>(RopeMaterialPath);
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
        {
            Debug.LogError("[HarpoonLauncherPrefabBuilder] URP Unlit shader not found.");
            return material;
        }
        if (material == null)
        {
            material = new Material(shader) { name = "Mat_HarpoonRope" };
            AssetDatabase.CreateAsset(material, RopeMaterialPath);
        }
        material.shader = shader;
        material.SetColor("_BaseColor", new Color(0.24f, 0.2f, 0.15f, 1f));
        EditorUtility.SetDirty(material);
        return material;
    }

    /// <summary>The mixer group the cab lever's loops use, so the launcher's loops land on the same bus.</summary>
    private static UnityEngine.Audio.AudioMixerGroup FindSfxMixerGroup()
    {
        var locomotive = AssetDatabase.LoadAssetAtPath<GameObject>(LocomotivePrefabPath);
        ThrottleLever lever = locomotive != null ? locomotive.GetComponentInChildren<ThrottleLever>(true) : null;
        AudioSource source = lever != null ? new SerializedObject(lever).FindProperty("_creakSource").objectReferenceValue as AudioSource : null;
        if (source == null || source.outputAudioMixerGroup == null)
            Debug.LogWarning("[HarpoonLauncherPrefabBuilder] No mixer group found on the ThrottleLever creak source; launcher loops use the default output.");
        return source != null ? source.outputAudioMixerGroup : null;
    }

    private static AudioSource AddLoopSource(Transform parent, string name, UnityEngine.Audio.AudioMixerGroup group)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var source = go.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.loop = true;
        source.spatialBlend = 1f;
        source.volume = 0f;
        source.dopplerLevel = 0f;
        source.outputAudioMixerGroup = group;
        return source;
    }

    private static void RegisterNetworkPrefabs()
    {
        var list = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(NetworkPrefabsPath);
        if (list == null)
        {
            Debug.LogError($"[HarpoonLauncherPrefabBuilder] Missing {NetworkPrefabsPath}.");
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

    // ─── Helpers ─────────────────────────────────────────────────────────────

    /// <summary>Plain MeshFilter/MeshRenderer copy of an FBX child (and its empty children), no nested model prefab.</summary>
    private static Transform CopyPart(Transform source, Transform parent, Vector3 localPosition)
    {
        var copy = new GameObject(source.name).transform;
        copy.SetParent(parent, false);
        copy.SetLocalPositionAndRotation(localPosition, source.localRotation);
        copy.localScale = source.localScale;

        if (source.TryGetComponent(out MeshFilter filter))
        {
            copy.gameObject.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
            copy.gameObject.AddComponent<MeshRenderer>().sharedMaterials = source.GetComponent<MeshRenderer>().sharedMaterials;
        }
        foreach (Transform child in source)
            CopyPart(child, copy, child.localPosition);
        return copy;
    }

    private static Transform AddEmpty(Transform parent, string name, Vector3 localPosition)
    {
        var t = new GameObject(name).transform;
        t.SetParent(parent, false);
        t.localPosition = localPosition;
        return t;
    }

    private static void AddBox(GameObject meshObject, Vector2? clampZ = null)
    {
        Bounds bounds = meshObject.GetComponent<MeshFilter>().sharedMesh.bounds;
        if (clampZ.HasValue)
        {
            Vector3 min = bounds.min, max = bounds.max;
            min.z = Mathf.Max(min.z, clampZ.Value.x);
            max.z = Mathf.Min(max.z, clampZ.Value.y);
            bounds.SetMinMax(min, max);
        }
        var box = meshObject.AddComponent<BoxCollider>();
        box.center = bounds.center;
        box.size = bounds.size;
    }

    /// <summary>A world item keeps its colliders on the root (HeldItemBase toggles them there).</summary>
    private static BoxCollider AddBoxOnRoot(GameObject root, MeshFilter filter)
    {
        Bounds bounds = filter.sharedMesh.bounds;
        var box = root.AddComponent<BoxCollider>();
        box.center = root.transform.InverseTransformPoint(filter.transform.TransformPoint(bounds.center));
        box.size = bounds.size;
        return box;
    }

    /// <summary>Front face of the barrel in cannon space, a hair out so the rope clears the mesh.</summary>
    private static float MuzzleZ(Transform cannon) => cannon.GetComponent<MeshFilter>().sharedMesh.bounds.max.z + 0.02f;

    private static float MeshBottom(Transform part)
    {
        Bounds bounds = part.GetComponent<MeshFilter>().sharedMesh.bounds;
        return part.localPosition.y + bounds.min.y;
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
