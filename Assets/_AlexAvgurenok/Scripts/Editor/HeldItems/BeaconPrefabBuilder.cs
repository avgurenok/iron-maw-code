using Avgurenok.API;
using Avgurenok.Gameplay;
using System.Linq;
using Unity.Netcode;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Builds the Carrier beacon from Models/Beacon/Beacon.fbx (one mesh Beacon_Body, Y up, origin = floor center,
/// materials M_Beacon_Steel / M_Beacon_Paint / M_Beacon_Lamp), idempotent:
///  • BeaconMount.prefab: BeaconMount + the PoiBeacon cloned from the station BeaconMast, retuned to the locomotive
///    headlight's tungsten, a steady slow pulse, 500/600 m range and a single thin occlusion ray; a small warm point light.
///  • Beacon.prefab: the carried Big item (BeaconItem, train or ground MountPlacementRules), from CoalBig.prefab's contents.
///  • Mat_Beacon_* (PSX Lit from Mat_Pouch, flat colors, the lamp emissive), both prefabs in DefaultNetworkPrefabs.
/// Model source: E:/Programs/3d/3d_Models/Beacon/Beacon.blend (scripts AgentScripts/blender/beacon_model.py + beacon_render.py, exec them in Blender). Rerun after any model change.
/// </summary>
public static class BeaconPrefabBuilder
{
    private const string ModelPath = "Assets/_AlexAvgurenok/Models/Beacon/Beacon.fbx";
    private const string MaterialFolder = "Assets/_AlexAvgurenok/Materials&Textures/Beacon";
    private const string MaterialTemplatePath = "Assets/_AlexAvgurenok/Materials&Textures/Pouch/Mat_Pouch.mat";
    private const string HologramMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/HarpoonLauncher/Mat_PlacementHologram.mat";
    private const string DonorPrefabPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Fuel/CoalBig.prefab";
    private const string MastPrefabPath = "Assets/_AlexAvgurenok/Prefabs/Buildings/BeaconMast.prefab";
    public const string ItemPrefabPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Deployables/Beacon.prefab";
    public const string MountPrefabPath = "Assets/_AlexAvgurenok/Prefabs/Interactables/Deployables/BeaconMount.prefab";
    private const string FlarePath = "Assets/_AlexAvgurenok/Materials&Textures/Beacon/Textures/T_BeaconGlow_Flare.png";
    /// <summary>Foot pads sink this far into the support (no base plate since 2026-11-30).</summary>
    private const float FootSink = 0.03f;
    private const string NetworkPrefabsPath = "Assets/DefaultNetworkPrefabs.asset";
    private const string BodyName = "Beacon_Body";

    private const float WeightKg = 30f;
    /// <summary>Locomotive headlight spot color (Locomotive.prefab "Spot Light").</summary>
    private static readonly Color Tungsten = new(1f, 0.769f, 0.541f);
    /// <summary>Lamp glass center above the floor (model: drum 2.00..2.39 m).</summary>
    private const float LampHeight = 2.2f;

    private static readonly (string Suffix, Color Color, float Emission)[] Palette =
    {
        ("Steel", new Color(0.16f, 0.17f, 0.18f), 0f),
        ("Paint", new Color(0.55f, 0.40f, 0.12f), 0f),
        ("Lamp", Tungsten, -1f), // -1 = PSX Lit Unlit (user 2026-11-30: natural glow, no emission)
    };

    [MenuItem("IRON MAW/Items/Rebuild Beacon")]
    public static void Rebuild()
    {
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
        // A single-mesh FBX imports with the mesh on its root.
        Transform body = model == null ? null
            : model.TryGetComponent(out MeshFilter _) ? model.transform : model.transform.Find(BodyName);
        if (body == null)
        {
            Debug.LogError($"[{nameof(BeaconPrefabBuilder)}] {ModelPath} missing or without {BodyName}.");
            return;
        }
        var hologram = AssetDatabase.LoadAssetAtPath<Material>(HologramMaterialPath);
        var mast = AssetDatabase.LoadAssetAtPath<GameObject>(MastPrefabPath);
        PoiBeacon mastBeacon = mast != null ? mast.GetComponentInChildren<PoiBeacon>(true) : null;
        if (hologram == null || mastBeacon == null)
        {
            Debug.LogError($"[{nameof(BeaconPrefabBuilder)}] Missing {HologramMaterialPath} or the PoiBeacon in {MastPrefabPath}.");
            return;
        }

        System.IO.Directory.CreateDirectory(MaterialFolder);
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(ItemPrefabPath)!);
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(MountPrefabPath)!);

        Material[] materials = MaterialsFor(body);
        if (materials == null) return;

        Texture2D flare = EnsureFlareSprite();
        if (flare == null) return;
        BuildMount(body, materials, mastBeacon, flare);
        BuildItem(body, materials, hologram);
        Link();
        RegisterNetworkPrefabs();
        AssetDatabase.SaveAssets();
        Debug.Log($"[{nameof(BeaconPrefabBuilder)}] Rebuilt {MountPrefabPath} and {ItemPrefabPath}.");
    }

    // ─── Materials ───────────────────────────────────────────────────────────

    /// <summary>FBX material M_Beacon_X -> Mat_Beacon_X (PSX Lit, flat color, no texture).</summary>
    private static Material[] MaterialsFor(Transform part)
    {
        var template = AssetDatabase.LoadAssetAtPath<Material>(MaterialTemplatePath);
        if (template == null)
        {
            Debug.LogError($"[{nameof(BeaconPrefabBuilder)}] Missing {MaterialTemplatePath}.");
            return null;
        }
        Material[] source = part.GetComponent<MeshRenderer>().sharedMaterials;
        var result = new Material[source.Length];
        for (int i = 0; i < source.Length; i++)
        {
            string suffix = source[i] != null ? source[i].name.Replace("M_Beacon_", "") : "Steel";
            var spec = Palette.FirstOrDefault(p => p.Suffix == suffix);
            if (spec.Suffix == null)
            {
                Debug.LogError($"[{nameof(BeaconPrefabBuilder)}] Unknown material {suffix} on {part.name}; using Steel.");
                spec = Palette[0];
            }
            result[i] = EnsureMaterial(spec.Suffix, spec.Color, spec.Emission, template);
        }
        return result;
    }

    private static Material EnsureMaterial(string suffix, Color color, float emission, Material template)
    {
        string materialPath = $"{MaterialFolder}/Mat_Beacon_{suffix}.mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
        if (material == null)
        {
            material = new Material(template) { name = $"Mat_Beacon_{suffix}" };
            AssetDatabase.CreateAsset(material, materialPath);
        }
        // Steel/Paint carry a 64x64 PSX grain (AgentScripts/blender/beacon_export.py, 0.5 m per tile); Lamp stays flat.
        string texPath = $"{MaterialFolder}/Textures/T_Beacon_{suffix}.png";
        var detail = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
        if (detail != null && AssetImporter.GetAtPath(texPath) is TextureImporter ti
            && (ti.filterMode != FilterMode.Point || ti.mipmapEnabled || ti.textureCompression != TextureImporterCompression.Uncompressed))
        {
            ti.filterMode = FilterMode.Point;
            ti.mipmapEnabled = false;
            ti.textureCompression = TextureImporterCompression.Uncompressed;
            ti.SaveAndReimport();
        }
        if (material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", detail);
        ClearLegacyMainTex(material);
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
        bool unlit = emission < 0f;
        if (material.HasProperty("_Unlit")) material.SetFloat("_Unlit", unlit ? 1f : 0f);
        if (unlit) material.EnableKeyword("_PSX_UNLIT");
        else material.DisableKeyword("_PSX_UNLIT");
        bool emissive = emission > 0f;
        if (material.HasProperty("_EmissionEnabled")) material.SetFloat("_EmissionEnabled", emissive ? 1f : 0f);
        if (material.HasProperty("_EmissionColor")) material.SetColor("_EmissionColor", emissive ? color * emission : Color.black);
        if (emissive) material.EnableKeyword("_EMISSION");
        else material.DisableKeyword("_EMISSION");
        // Keywords + ShadowCaster pass from the properties (an Unlit glass casts no shadow), like the inspector does.
        Avgurenok.Editor.PSXMaterialConverter.SyncKeywords(material);
        EditorUtility.SetDirty(material);
        return material;
    }

    /// <summary>The Pouch template serializes T_Pouch_Base_Color under the legacy _MainTex (not a shader property, so
    /// SetTexture is a no-op). On thin lattice beams its cube UVs magnify a few texels into a smear: stay flat color.</summary>
    private static void ClearLegacyMainTex(Material material)
    {
        var so = new SerializedObject(material);
        SerializedProperty envs = so.FindProperty("m_SavedProperties.m_TexEnvs");
        for (int i = 0; i < envs.arraySize; i++)
        {
            SerializedProperty e = envs.GetArrayElementAtIndex(i);
            if (e.FindPropertyRelative("first").stringValue != "_MainTex") continue;
            e.FindPropertyRelative("second.m_Texture").objectReferenceValue = null;
        }
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    // ─── Mount ───────────────────────────────────────────────────────────────

    private static void BuildMount(Transform body, Material[] materials, PoiBeacon mastBeacon, Texture2D flare)
    {
        var root = new GameObject("BeaconMount");
        try
        {
            MeshRenderer mesh = CopyMesh(body, root.transform, materials);
            // No base plate: the four foot pads bite a little into the floor (hides small gaps on uneven support).
            mesh.transform.localPosition += Vector3.down * FootSink;
            Bounds bounds = mesh.GetComponent<MeshFilter>().sharedMesh.bounds;
            // Tower box (lattice: one box is enough to stand against and to aim at for dismantle).
            var box = mesh.gameObject.AddComponent<BoxCollider>();
            box.center = bounds.center;
            box.size = new Vector3(bounds.size.x * 0.8f, bounds.size.y, bounds.size.z * 0.8f);

            // Signal: a direct child of the root, so PoiBeacon's self-occlusion skip covers the whole mast.
            GameObject signal = Object.Instantiate(mastBeacon.gameObject, root.transform, false);
            signal.name = "Signal";
            signal.transform.SetLocalPositionAndRotation(new Vector3(0f, LampHeight, 0f), Quaternion.identity);
            PoiBeacon beacon = signal.GetComponent<PoiBeacon>();
            TuneSignal(beacon, flare);

            var lightGo = new GameObject("LampLight");
            lightGo.transform.SetParent(root.transform, false);
            lightGo.transform.localPosition = new Vector3(0f, LampHeight, 0f);
            var lamp = lightGo.AddComponent<Light>();
            lamp.type = LightType.Point;
            lamp.color = Tungsten;
            // Lights the mast and the floor around it (user 2026-11-30: 2.5 / 7 m was too weak); flickers with the flame.
            lamp.range = 14f;
            lamp.intensity = 14f;
            lamp.shadows = LightShadows.None;
            // Glows in the volumetric fog (user 2026-12-01): intensity 4, no fog shadows.
            var fog = lightGo.AddComponent<FogLightResponse>();
            fog.Volumetric = true;
            fog.FogIntensity = 4f;
            fog.FogShadows = false;

            var netObj = root.AddComponent<NetworkObject>();
            var netSo = new SerializedObject(netObj);
            netSo.FindProperty("AutoObjectParentSync").boolValue = false;
            netSo.FindProperty("DontDestroyWithOwner").boolValue = true;
            netSo.ApplyModifiedPropertiesWithoutUndo();

            var mount = root.AddComponent<BeaconMount>();
            var so = new SerializedObject(mount);
            so.FindProperty("_body").objectReferenceValue = box;
            so.FindProperty("_beacon").objectReferenceValue = beacon;
            so.FindProperty("_lampLight").objectReferenceValue = lamp;
            // Low enough that the glass keeps its hue (x2.5+ tonemapped to near-white in playtest).
            // Unlit glass clips per channel above 1: x1.4 lifts dark hues (blue) toward a bright lamp (user 2026-11-30).
            so.FindProperty("_lampEmission").floatValue = 1.4f;
            so.FindProperty("_glassFloor").floatValue = 0.6f;
            SetArray(so.FindProperty("_outlineRenderers"), new Object[] { mesh });
            so.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(root, MountPrefabPath);
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }

    /// <summary>Station mast values -> Carrier beacon: flare sprite, long range, slow flame flicker, one thin ray.
    /// The color is set at runtime (BeaconMount, BeaconPalette).</summary>
    private static void TuneSignal(PoiBeacon beacon, Texture2D flare)
    {
        var so = new SerializedObject(beacon);
        so.FindProperty("_alwaysDrawGizmos").boolValue = false;
        so.FindProperty("_glowSprite").objectReferenceValue = flare;
        so.FindProperty("_signalColor").colorValue = BeaconPalette.Get(BeaconPalette.Default);
        // The flare's bright core clips to white, its dim halo and rays keep the hue (user reference: lens flare).
        so.FindProperty("_emissionIntensity").floatValue = 7f;
        // Never smaller than ~3.5 deg on screen: the sprite's visible core is a fraction of its radius.
        so.FindProperty("_scaleMode").enumValueIndex = (int)BeaconScaleMode.MinimumScreenSize;
        so.FindProperty("_worldSize").floatValue = 6f;
        so.FindProperty("_angularSizeDegrees").floatValue = 3.5f;
        // The train it is bolted to (railings, platform roof) never hides it from afar; within 40 m occlusion is exact
        // (a player in the cab under a roof beacon saw it through the roof) and without grace.
        so.FindProperty("_ignoreRootHits").boolValue = true;
        so.FindProperty("_strictOcclusionRange").floatValue = 40f;
        // Forest (user 2026-11-30: it kept vanishing): three rays 0.6 m apart, blocked only if all are, and once seen
        // it stays 5 s after the last clear check.
        so.FindProperty("_occlusionProbeSpread").floatValue = 0.6f;
        so.FindProperty("_occlusionGraceSeconds").floatValue = 5f;
        // Warmth Critical lowers exposure and saturation: the lost player needs the beacon most then.
        so.FindProperty("_compensateGrading").boolValue = true;
        so.FindProperty("_fullSignalDistance").floatValue = 500f;
        so.FindProperty("_maxSignalDistance").floatValue = 600f;
        // Close up the lamp itself is visible; the glow fades in past a few meters.
        so.FindProperty("_nearFadeStart").floatValue = 14f;
        so.FindProperty("_nearFadeEnd").floatValue = 5f;
        // One thin center ray, no sphere: a trunk or branch beside the line of sight never hides the lamp.
        so.FindProperty("_occlusionCastRadius").floatValue = 0.01f;
        so.FindProperty("_thinRayNearRange").floatValue = 0f;
        so.FindProperty("_occlusionFadeSpeed").floatValue = 3f;
        so.FindProperty("_lightCullDistance").floatValue = 0f;

        SerializedProperty blink = so.FindProperty("_blink");
        // A fire inside the lamp (user 2026-11-30): slow swells and deep sags down to 15%, never dark.
        blink.FindPropertyRelative("_mode").enumValueIndex = (int)BeaconBlinkMode.Flame;
        blink.FindPropertyRelative("_flameFloor").floatValue = 0.15f;
        blink.FindPropertyRelative("_flameHz").floatValue = 0.6f;
        // No random blackouts: the Carrier's lamp never dies.
        blink.FindPropertyRelative("_faultsEnabled").boolValue = false;
        blink.FindPropertyRelative("_faultChance").floatValue = 0f;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    /// <summary>
    /// T_BeaconGlow_Flare.png: small white-hot core, a faint wide halo and thin rays (4 long, 4 short diagonal), all
    /// dim toward the rim. Shape in alpha (BeaconGlow.shader samples it in 2D). Regenerated each run (deterministic).
    /// </summary>
    private static Texture2D EnsureFlareSprite()
    {
        const int size = 128;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float u = (x + 0.5f) / size * 2f - 1f, v = (y + 0.5f) / size * 2f - 1f;
            float r = Mathf.Sqrt(u * u + v * v);
            float rim = Mathf.Clamp01(1f - r);
            float core = Mathf.Exp(-(r / 0.07f) * (r / 0.07f));
            // Dim halo: at x12 / 0.22 it read as a pink disc at 100 m (playtest); now it fades out without an edge.
            float halo = 0.12f * Mathf.Exp(-(r / 0.22f) * (r / 0.22f)) + 0.03f * rim * rim * rim;
            float a = Mathf.Atan2(v, u);
            float straight = Ray(a, 0f, 4, r, 0.010f) * 0.55f * Mathf.Pow(rim, 1.6f);
            float diagonal = Ray(a, Mathf.PI / 4f, 4, r, 0.007f) * 0.3f * Mathf.Pow(Mathf.Clamp01(1f - r * 1.6f), 1.6f);
            float alpha = Mathf.Clamp01((core + halo + straight + diagonal) * Mathf.SmoothStep(0f, 1f, rim * 4f));
            pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
        }
        tex.SetPixels32(pixels);
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FlarePath)!);
        System.IO.File.WriteAllBytes(FlarePath, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(FlarePath, ImportAssetOptions.ForceUpdate);

        var importer = AssetImporter.GetAtPath(FlarePath) as TextureImporter;
        if (importer == null)
        {
            Debug.LogError($"[{nameof(BeaconPrefabBuilder)}] {FlarePath} did not import.");
            return null;
        }
        importer.textureType = TextureImporterType.Default;
        importer.alphaIsTransparency = true;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.filterMode = FilterMode.Bilinear;
        importer.mipmapEnabled = true;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(FlarePath);
    }

    /// <summary>1 on a thin ray (count rays from offset), falling off with the perpendicular distance (in UV radius units).</summary>
    private static float Ray(float angle, float offset, int count, float r, float width)
    {
        float step = Mathf.PI * 2f / count;
        float d = Mathf.Repeat(angle - offset + step * 0.5f, step) - step * 0.5f;
        float perpendicular = Mathf.Abs(Mathf.Sin(d)) * r;
        return Mathf.Exp(-(perpendicular / width) * (perpendicular / width));
    }

    // ─── Item ────────────────────────────────────────────────────────────────

    private static void BuildItem(Transform body, Material[] materials, Material hologram)
    {
        GameObject root = PrefabUtility.LoadPrefabContents(DonorPrefabPath);
        try
        {
            root.name = "Beacon";
            root.transform.localScale = Vector3.one;

            HeldItemBase donor = root.GetComponent<HeldItemBase>();
            var item = root.AddComponent<BeaconItem>();
            CopyMatchingProperties(donor, item);
            Object.DestroyImmediate(donor);

            foreach (Collider c in root.GetComponents<Collider>()) Object.DestroyImmediate(c);
            foreach (Transform child in root.transform.Cast<Transform>().ToArray()) Object.DestroyImmediate(child.gameObject);

            // Root at the mast's middle so the in-hand pose turns around what the player sees.
            var visual = new GameObject("Mesh").transform;
            visual.SetParent(root.transform, false);
            MeshRenderer mesh = CopyMesh(body, visual, materials);
            Bounds bounds = mesh.GetComponent<MeshFilter>().sharedMesh.bounds;
            visual.localPosition = -bounds.center;

            var box = root.AddComponent<BoxCollider>();
            box.center = Vector3.zero;
            box.size = new Vector3(bounds.size.x * 0.8f, bounds.size.y, bounds.size.z * 0.8f);

            root.GetComponent<Rigidbody>().mass = 25f;

            var so = new SerializedObject(item);
            so.FindProperty("_visualRoot").objectReferenceValue = visual;
            so.FindProperty("_lampEmission").floatValue = 1.4f; // carried + vitrine, same as the mount
            so.FindProperty("_itemSize").intValue = (int)ItemSize.Big;
            so.FindProperty("_weightKg").floatValue = WeightKg;
            so.FindProperty("_isCanBeUsed").boolValue = true;
            so.FindProperty("_audio._useClip").intValue = (int)SFXType.None;
            so.FindProperty("_audio._pickupClip").intValue = (int)SFXType.LargeMetalItemPickingUp0;
            // Carried lying across the body (mast along the player's right), at waist height, low enough to see over.
            so.FindProperty("_holdOffset").vector3Value = new Vector3(0f, -0.43f, 0.9f);
            so.FindProperty("_carryEuler").vector3Value = new Vector3(0f, 0f, 90f);
            so.FindProperty("_hologramMaterial").objectReferenceValue = hologram;
            so.FindProperty("_noFootingNotice").stringValue = "THE BEACON NEEDS FIRM, LEVEL FOOTING.";
            so.FindProperty("_refusedNotice").stringValue = "THE BEACON DID NOT TAKE HOLD.";
            SerializedProperty placement = so.FindProperty("_placement");
            // Lenient footprint (user 2026-11-30): the base plate's core and the mast above it, not the full splayed
            // feet, centre support only; the Carrier's clutter rarely refuses it. Mount space, lifted 2 cm off the floor.
            var center = new Vector3(0f, 1.42f, 0f);
            var size = new Vector3(0.6f, 2.76f, 0.6f);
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

    private static void Link()
    {
        var itemPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(ItemPrefabPath);
        var mountPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(MountPrefabPath);

        GameObject mountRoot = PrefabUtility.LoadPrefabContents(MountPrefabPath);
        try
        {
            var so = new SerializedObject(mountRoot.GetComponent<BeaconMount>());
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
            var so = new SerializedObject(itemRoot.GetComponent<BeaconItem>());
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
            Debug.LogError($"[{nameof(BeaconPrefabBuilder)}] Missing {NetworkPrefabsPath}.");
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
