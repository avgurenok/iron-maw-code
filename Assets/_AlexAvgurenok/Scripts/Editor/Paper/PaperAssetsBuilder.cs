using System.IO;
using System.Linq;
using Avgurenok.API;
using Avgurenok.Gameplay;
using TMPro;
using Unity.Netcode;
using UnityEditor;
using UnityEngine;
using UnityEngine.TextCore;
using UnityEngine.TextCore.LowLevel;

/// <summary>
/// Builds everything a printed sheet needs from code, idempotently (existing assets keep their GUIDs):
/// the 8x16 bitmap font baked from PxPlus_IBM_VGA8, the sheet and stand-in meshes, the lit and reading
/// (unlit, no PSX warp) materials, the paper physics material and PaperSheet.prefab, whose networking
/// components are copied from Meat.prefab so a sheet behaves like every other small item.
/// The locomotive printer is built by LocomotiveRigBuilder (IRON MAW/Train/Rebuild Printer).
/// </summary>
public static class PaperAssetsBuilder
{
    private const string FontTtfPath = "Assets/TextMesh Pro/Resources/Fonts & Materials/PxPlus_IBM_VGA8.ttf";
    private const string FontAssetPath = "Assets/_AlexAvgurenok/Settings/UI/PaperFont.asset";
    private const string ModelFolder = "Assets/_AlexAvgurenok/Models/Paper";
    private const string SheetMeshPath = ModelFolder + "/PaperSheet.asset";
    private const string FeedMeshPath = ModelFolder + "/PaperFeed.asset";
    private const string MaterialFolder = "Assets/_AlexAvgurenok/Materials&Textures/Paper";
    private const string SheetMaterialPath = MaterialFolder + "/M_PaperSheet.mat";
    private const string ReadingMaterialPath = MaterialFolder + "/M_PaperSheet_Reading.mat";
    private const string StuckMaterialPath = MaterialFolder + "/M_PaperSheet_Stuck.mat";
    private const string PhysicsMaterialPath = MaterialFolder + "/PM_Paper.asset";
    private const string HologramMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/HarpoonLauncher/Mat_PlacementHologram.mat";
    private const string DonorPrefabPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Fuel/Meat.prefab";
    public const string SheetPrefabPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/PaperSheet.prefab";
    private const string NetworkPrefabsPath = "Assets/DefaultNetworkPrefabs.asset";

    private const string Charset =
        " !\"#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~" +
        "°═─│║♥♦♣♠☺☻♪♫☼▲►◄▼§¶⌂Ω∞≡π±÷√↕↔→←↑↓•○◘◙■▪█▓▒░" +
        "АБВГДЕЁЖЗИЙКЛМНОПРСТУФХЦЧШЩЪЫЬЭЮЯабвгдеёжзийклмнопрстуфхцчшщъыьэюя№«»—";

    private const int CellWidth = 8, CellHeight = 16;

    // Sheet: width x length (m); the visible faces sit this far off the center plane.
    private static readonly Vector2 SheetSize = new(0.34f, 0.48f);
    private const float HalfThickness = 0.0008f;
    // The quad sits at the box center: half of this is the gap that keeps a landed sheet from z-fighting the floor.
    private const float ColliderThickness = 0.02f;
    // A texel of the blank top margin: the back of the sheet samples only paper.
    private static readonly Vector2 BlankUv = new(0.03f, 0.97f);

    private static readonly Vector3 HoldOffset = new(0.22f, -0.24f, 0.46f);

    public static Mesh FeedMesh => AssetDatabase.LoadAssetAtPath<Mesh>(FeedMeshPath);
    public static Material SheetMaterial => AssetDatabase.LoadAssetAtPath<Material>(SheetMaterialPath);

    [MenuItem("IRON MAW/Paper/Rebuild Paper Assets")]
    public static void Build()
    {
        EnsureFolder(ModelFolder);
        EnsureFolder(MaterialFolder);

        PaperFontSO font = BakeFont();
        Mesh sheetMesh = SaveMesh(SheetMeshPath, BuildQuad("PaperSheet", -SheetSize.x * 0.5f, SheetSize.x * 0.5f, -SheetSize.y * 0.5f, SheetSize.y * 0.5f));
        SaveMesh(FeedMeshPath, BuildQuad("PaperFeed", -0.5f, 0.5f, -1f, 0f));
        (Material lit, Material reading, Material stuck) = BuildMaterials();
        EnsureAlertMaterial();
        PhysicsMaterial physics = BuildPhysicsMaterial();
        BuildPrefab(font, sheetMesh, lit, reading, stuck, physics);
        RegisterNetworkPrefab();

        AssetDatabase.SaveAssets();
        Debug.Log($"[PaperAssetsBuilder] Rebuilt {SheetPrefabPath}");
    }

    /// <summary>The sheet prefab, built first if it does not exist yet.</summary>
    public static PaperSheet EnsureSheetPrefab()
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(SheetPrefabPath);
        if (prefab == null)
        {
            Build();
            prefab = AssetDatabase.LoadAssetAtPath<GameObject>(SheetPrefabPath);
        }
        return prefab.GetComponent<PaperSheet>();
    }

    // ─── Font ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Rasterizes the VGA font through a throwaway dynamic TMP font asset in RASTER mode (1-bit alpha). At 16 pt
    /// the font maps 1:1 onto its 8x16 cell; each glyph is placed by its bearings against the ascent line.
    /// </summary>
    private static PaperFontSO BakeFont()
    {
        var ttf = AssetDatabase.LoadAssetAtPath<Font>(FontTtfPath);
        TMP_FontAsset raster = TMP_FontAsset.CreateFontAsset(ttf, CellHeight, 1, GlyphRenderMode.RASTER, 512, 512, AtlasPopulationMode.Dynamic, false);
        try
        {
            raster.TryAddCharacters(Charset, out string missing);
            if (!string.IsNullOrEmpty(missing)) Debug.Log($"[PaperAssetsBuilder] Font lacks '{missing}', skipped.");

            int ascent = Mathf.RoundToInt(raster.faceInfo.ascentLine);
            Texture2D atlas = raster.atlasTexture;
            Color32[] pixels = atlas.GetPixels32();

            var charset = new System.Text.StringBuilder();
            var rows = new System.Collections.Generic.List<byte>();
            foreach (char c in Charset.Distinct())
            {
                if (!raster.characterLookupTable.TryGetValue(c, out TMP_Character character)) continue;
                Glyph glyph = character.glyph;
                GlyphMetrics m = glyph.metrics;
                GlyphRect r = glyph.glyphRect;

                var cell = new byte[CellHeight];
                int left = Mathf.RoundToInt(m.horizontalBearingX);
                int top = ascent - Mathf.RoundToInt(m.horizontalBearingY);
                for (int gy = 0; gy < r.height; gy++)
                for (int gx = 0; gx < r.width; gx++)
                {
                    // Atlas rows run bottom-up; gy counts from the glyph's top.
                    if (pixels[(r.y + r.height - 1 - gy) * atlas.width + r.x + gx].a < 128) continue;
                    int x = left + gx, y = top + gy;
                    if ((uint)x < CellWidth && (uint)y < CellHeight) cell[y] |= (byte)(0x80 >> x);
                }

                charset.Append(c);
                rows.AddRange(cell);
            }

            var font = LoadOrCreate<PaperFontSO>(FontAssetPath);
            font.EditorSetData(charset.ToString(), CellWidth, CellHeight, rows.ToArray());
            EditorUtility.SetDirty(font);
            return font;
        }
        finally
        {
            Object.DestroyImmediate(raster.atlasTexture);
            Object.DestroyImmediate(raster.material);
            Object.DestroyImmediate(raster);
        }
    }

    // ─── Meshes ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Flat sheet in XZ: printed face up (+Y, u along +X, v along +Z = top of the page), blank face down.
    /// </summary>
    private static Mesh BuildQuad(string name, float x0, float x1, float z0, float z1)
    {
        float t = HalfThickness;
        var mesh = new Mesh { name = name };
        mesh.vertices = new[]
        {
            new Vector3(x0, t, z0), new Vector3(x0, t, z1), new Vector3(x1, t, z1), new Vector3(x1, t, z0),
            new Vector3(x0, -t, z0), new Vector3(x0, -t, z1), new Vector3(x1, -t, z1), new Vector3(x1, -t, z0),
        };
        mesh.uv = new[]
        {
            new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f),
            BlankUv, BlankUv, BlankUv, BlankUv,
        };
        mesh.normals = new[]
        {
            Vector3.up, Vector3.up, Vector3.up, Vector3.up,
            Vector3.down, Vector3.down, Vector3.down, Vector3.down,
        };
        mesh.triangles = new[] { 0, 1, 2, 0, 2, 3, 4, 6, 5, 4, 7, 6 };
        mesh.RecalculateBounds();
        return mesh;
    }

    private static Mesh SaveMesh(string path, Mesh built)
    {
        var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (existing == null)
        {
            AssetDatabase.CreateAsset(built, path);
            return built;
        }

        existing.Clear();
        existing.vertices = built.vertices;
        existing.uv = built.uv;
        existing.normals = built.normals;
        existing.triangles = built.triangles;
        existing.RecalculateBounds();
        EditorUtility.SetDirty(existing);
        Object.DestroyImmediate(built);
        return existing;
    }

    // ─── Alert sprite ───────────────────────────────────────────────────────

    private const string AlertTexturePath = MaterialFolder + "/T_PaperAlert.png";
    private const string AlertMaterialPath = MaterialFolder + "/M_PaperAlert.mat";

    // 7x15 pixel '!': x = outline, y = yellow, h = highlight.
    private static readonly string[] AlertArt =
    {
        ".xxxxx.",
        "xyhhyyx",
        "xyhyyyx",
        "xyhyyyx",
        "xyyyyyx",
        "xyyyyyx",
        ".xyyyx.",
        ".xyyyx.",
        "..xyx..",
        "..xxx..",
        ".......",
        ".xxxxx.",
        "xyhyyyx",
        "xyyyyyx",
        ".xxxxx.",
    };

    /// <summary>The '!' material (unlit, alpha-clipped, two-sided), built with its texture if missing.</summary>
    public static Material EnsureAlertMaterial()
    {
        EnsureFolder(MaterialFolder);
        Texture2D texture = BuildAlertTexture();
        Material material = LoadOrCreateMaterial(AlertMaterialPath, Shader.Find("IRON MAW/PSX Lit"));
        material.SetTexture("_BaseMap", texture);
        material.SetColor("_BaseColor", Color.white);
        material.SetFloat("_Unlit", 1f);
        material.EnableKeyword("_PSX_UNLIT");
        material.SetFloat("_AlphaClip", 1f);
        material.EnableKeyword("_ALPHATEST_ON");
        material.SetFloat("_Cutoff", 0.5f);
        material.SetFloat("_Cull", 0f);
        material.SetFloat("_SnapStrength", 0f);
        material.SetFloat("_AffineStrength", 0f);
        material.SetFloat("_CastShadows", 0f);
        material.SetShaderPassEnabled("ShadowCaster", false);
        EditorUtility.SetDirty(material);
        AssetDatabase.SaveAssets();
        return material;
    }

    private static Texture2D BuildAlertTexture()
    {
        int w = AlertArt[0].Length, h = AlertArt.Length;
        var texture = new Texture2D(w, h, TextureFormat.RGBA32, false);
        var outline = new Color32(70, 40, 0, 255);
        var yellow = new Color32(255, 214, 20, 255);
        var highlight = new Color32(255, 246, 150, 255);
        var pixels = new Color32[w * h];
        for (int row = 0; row < h; row++)
        for (int x = 0; x < w; x++)
        {
            pixels[(h - 1 - row) * w + x] = AlertArt[row][x] switch
            {
                'x' => outline,
                'y' => yellow,
                'h' => highlight,
                _ => new Color32(0, 0, 0, 0),
            };
        }
        texture.SetPixels32(pixels);
        File.WriteAllBytes(AlertTexturePath, texture.EncodeToPNG());
        Object.DestroyImmediate(texture);
        AssetDatabase.ImportAsset(AlertTexturePath, ImportAssetOptions.ForceUpdate);

        var importer = (TextureImporter)AssetImporter.GetAtPath(AlertTexturePath);
        importer.textureType = TextureImporterType.Default;
        importer.filterMode = FilterMode.Point;
        importer.mipmapEnabled = false;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.alphaIsTransparency = true;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.npotScale = TextureImporterNPOTScale.None;
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(AlertTexturePath);
    }

    // ─── Materials ──────────────────────────────────────────────────────────

    private static (Material lit, Material reading, Material stuck) BuildMaterials()
    {
        Shader psx = Shader.Find("IRON MAW/PSX Lit");
        Material lit = LoadOrCreateMaterial(SheetMaterialPath, psx);
        // Four vertices: Gouraud would light the whole sheet as one flat value.
        lit.SetFloat("_PSXLighting", 1f);
        lit.DisableKeyword("_PSXLIGHTING_VERTEX");
        lit.EnableKeyword("_PSXLIGHTING_PIXEL");
        lit.SetFloat("_Unlit", 0f);
        lit.DisableKeyword("_PSX_UNLIT");
        lit.SetColor("_BaseColor", Color.white);
        EditorUtility.SetDirty(lit);

        Material reading = LoadOrCreateMaterial(ReadingMaterialPath, psx);
        reading.CopyPropertiesFromMaterial(lit);
        reading.shaderKeywords = lit.shaderKeywords;
        reading.SetFloat("_Unlit", 1f);
        reading.EnableKeyword("_PSX_UNLIT");
        // A sheet at arm's length: vertex snap and affine warp would wobble the text.
        reading.SetFloat("_SnapStrength", 0f);
        reading.SetFloat("_AffineStrength", 0f);
        EditorUtility.SetDirty(reading);

        // Same depth offset as the hull's mesh decals: wall and sheet vertices snap to the screen grid
        // independently, which at grazing angles is centimeters of depth.
        Material stuck = LoadOrCreateMaterial(StuckMaterialPath, psx);
        stuck.CopyPropertiesFromMaterial(lit);
        stuck.shaderKeywords = lit.shaderKeywords;
        stuck.SetFloat("_DepthOffsetFactor", -3f);
        stuck.SetFloat("_DepthOffsetUnits", -3f);
        EditorUtility.SetDirty(stuck);
        return (lit, reading, stuck);
    }

    private static Material LoadOrCreateMaterial(string path, Shader shader)
    {
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material != null)
        {
            if (material.shader != shader) material.shader = shader;
            return material;
        }
        material = new Material(shader) { name = Path.GetFileNameWithoutExtension(path) };
        AssetDatabase.CreateAsset(material, path);
        return material;
    }

    private static PhysicsMaterial BuildPhysicsMaterial()
    {
        var material = AssetDatabase.LoadAssetAtPath<PhysicsMaterial>(PhysicsMaterialPath);
        if (material == null)
        {
            material = new PhysicsMaterial("PM_Paper");
            AssetDatabase.CreateAsset(material, PhysicsMaterialPath);
        }
        // Paper doesn't bounce and doesn't slide off a tilted bench.
        material.dynamicFriction = 0.6f;
        material.staticFriction = 0.75f;
        material.bounciness = 0f;
        material.bounceCombine = PhysicsMaterialCombine.Minimum;
        EditorUtility.SetDirty(material);
        return material;
    }

    // ─── Prefab ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Starts from Meat.prefab's contents (NetworkObject flags, rigidbody sync, train sync, dormancy, frost,
    /// clip detection, audio) and swaps the item class, mesh and collider. Saved under a new path, so it is a new
    /// prefab with its own GUID and NetworkObject hash.
    /// </summary>
    private static void BuildPrefab(PaperFontSO font, Mesh mesh, Material lit, Material reading, Material stuck, PhysicsMaterial physics)
    {
        // Hand-tuned values (sounds, fuel, stick mask) of the existing prefab survive a rebuild.
        GameObject previous = AssetDatabase.LoadAssetAtPath<GameObject>(SheetPrefabPath) != null
            ? PrefabUtility.LoadPrefabContents(SheetPrefabPath)
            : null;
        GameObject root = PrefabUtility.LoadPrefabContents(DonorPrefabPath);
        try
        {
            root.name = "PaperSheet";
            root.transform.localScale = Vector3.one;

            HeldItemBase donor = root.GetComponent<HeldItemBase>();
            var sheet = root.AddComponent<PaperSheet>();
            CopyMatchingProperties(donor, sheet);
            Object.DestroyImmediate(donor);

            foreach (Collider c in root.GetComponents<Collider>()) Object.DestroyImmediate(c);
            foreach (Transform child in root.transform.Cast<Transform>().ToArray()) Object.DestroyImmediate(child.gameObject);

            var box = root.AddComponent<BoxCollider>();
            box.size = new Vector3(SheetSize.x, ColliderThickness, SheetSize.y);
            box.sharedMaterial = physics;

            var body = root.GetComponent<Rigidbody>();
            body.mass = 0.05f;
            body.linearDamping = 1.5f;
            body.angularDamping = 2.5f;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic; // a 4 mm box tunnels otherwise
            body.interpolation = RigidbodyInterpolation.Interpolate;

            var visual = new GameObject("Visual");
            visual.transform.SetParent(root.transform, false);
            visual.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = visual.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = lit;

            // PlayerBodyAnimator's IK hand target: the bottom edge, where a reader holds a page.
            var grip = new GameObject("HandGrip");
            grip.transform.SetParent(visual.transform, false);
            grip.transform.localPosition = new Vector3(0f, 0f, -SheetSize.y * 0.5f + 0.04f);

            var so = new SerializedObject(sheet);
            so.FindProperty("_font").objectReferenceValue = font;
            so.FindProperty("_sheetRenderer").objectReferenceValue = renderer;
            so.FindProperty("_readingMaterial").objectReferenceValue = reading;
            so.FindProperty("_stuckMaterial").objectReferenceValue = stuck;
            var hologram = AssetDatabase.LoadAssetAtPath<Material>(HologramMaterialPath);
            if (hologram == null) Debug.LogError($"[PaperAssetsBuilder] Missing '{HologramMaterialPath}': run IRON MAW/Items/Rebuild Harpoon Launcher first.");
            so.FindProperty("_hologramMaterial").objectReferenceValue = hologram;
            so.FindProperty("_size").vector2Value = SheetSize;
            so.FindProperty("_visualRoot").objectReferenceValue = visual.transform;
            so.FindProperty("_holdOffset").vector3Value = HoldOffset;
            so.FindProperty("_itemSize").intValue = (int)ItemSize.Small;
            so.FindProperty("_isCanBeUsed").boolValue = true;
            so.FindProperty("_audio._pickupClip").intValue = (int)SFXType.PickingUpCloth0;
            so.FindProperty("_audio._useClip").intValue = (int)SFXType.None;
            if (previous != null) CopyPreserved(new SerializedObject(previous.GetComponent<PaperSheet>()), so);
            so.ApplyModifiedPropertiesWithoutUndo();

            var clip = new SerializedObject(root.GetComponent<HeldItemClipDetector>());
            SetArray(clip.FindProperty("_renderers"), renderer);
            SetArray(clip.FindProperty("_checkColliders"), box);
            clip.ApplyModifiedPropertiesWithoutUndo();

            var networkObject = new SerializedObject(root.GetComponent<NetworkObject>());
            networkObject.FindProperty("InScenePlacedSourceGlobalObjectIdHash").uintValue = 0;
            networkObject.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(root, SheetPrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
            if (previous != null) PrefabUtility.UnloadPrefabContents(previous);
        }
    }

    private static readonly string[] PreservedPaths =
    {
        "_audio", "_fallSfx", "_fallVolume", "_fallMinImpactSpeed", "_fallCooldown", "_fallSfxMinDistance", "_fallSfxMaxDistance",
        "_stickSfx", "_stickSfxMinDistance", "_stickSfxMaxDistance", "_stickMask", "_fuelCategory", "_fuelPressure", "_weightKg",
    };

    private static void CopyPreserved(SerializedObject from, SerializedObject to)
    {
        foreach (string path in PreservedPaths)
        {
            SerializedProperty source = from.FindProperty(path), target = to.FindProperty(path);
            if (source != null && target != null) to.CopyFromSerializedProperty(source);
            else Debug.LogWarning($"[PaperAssetsBuilder] Could not preserve '{path}'.");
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
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(SheetPrefabPath);
        if (list == null || prefab == null || list.PrefabList.Any(p => p.Prefab == prefab)) return;

        list.Add(new NetworkPrefab { Prefab = prefab });
        EditorUtility.SetDirty(list);
    }

    // ─── Helpers ────────────────────────────────────────────────────────────

    private static T LoadOrCreate<T>(string path) where T : ScriptableObject
    {
        var asset = AssetDatabase.LoadAssetAtPath<T>(path);
        if (asset != null) return asset;
        asset = ScriptableObject.CreateInstance<T>();
        AssetDatabase.CreateAsset(asset, path);
        return asset;
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = Path.GetDirectoryName(path)?.Replace('\\', '/');
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }
}
