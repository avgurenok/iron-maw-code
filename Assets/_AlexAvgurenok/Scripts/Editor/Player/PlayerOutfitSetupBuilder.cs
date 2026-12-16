using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avgurenok.API;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Outfits in one click. Idempotent: drop new textures into the folder and rebuild.
///
///   1. Pieces: T_Body_&lt;Name&gt;_{Clean,Bloodied,Torn,NoArm}.png = a uniform, T_Boots_&lt;Name&gt;.png = boots
///      (MONSTER_* skipped: the Hunter's). One OutfitPieceSO each in Settings/Player/Outfits.
///   2. OutfitCatalog: keeps the existing order (indices are network/save ids), appends new pieces; on first build
///      the starting pieces (Blue, Camel) go to index 0.
///   3. One shared material per slot: M_Forgotten_Body / M_Forgotten_Boots / M_Forgotten_Face, base map = the
///      starting piece. Hair materials get T_Hair (still tinted by the contributor's color).
///   4. forgotten52.fbx and forgotten52_fp.fbx: every body-like source material remaps to M_Forgotten_Body.
///   5. Player.prefab: ForgottenAppearance gets catalog + slot materials, PlayerOutfitSync sits next to it,
///      PlayerComponentsContainer references it. Then run Setup Death And Corpse (corpse copies the appearance).
///   6. Meta shop: an unpriced piece gets its default Sovereign price (DefaultPrice; tune on the asset afterwards,
///      a set price is kept); Persistent.unity Bootstrapper._metaShops lists the catalog (the wallet reads it).
/// </summary>
public static class PlayerOutfitSetupBuilder
{
    private const string Root = "Assets/_AlexAvgurenok/Materials&Textures/PLAYER_(forgotten)";
    private const string TextureDir = Root + "/Textures";
    private const string OutfitDir = "Assets/_AlexAvgurenok/Settings/Player/Outfits";
    private const string CatalogPath = OutfitDir + "/OutfitCatalog.asset";
    private const string PlayerPath = "Assets/_AlexAvgurenok/Prefabs/Player.prefab";
    private const string ModelDir = "Assets/_AlexAvgurenok/Models/PLAYER_(forgotten)";
    private static readonly string[] Models = { ModelDir + "/forgotten52.fbx", ModelDir + "/forgotten52_fp.fbx" };

    private const string BodyPath = Root + "/M_Forgotten_Body.mat";
    private const string BootsPath = Root + "/M_Forgotten_Boots.mat";
    private const string FacePath = Root + "/M_Forgotten_Face.mat";
    private const string HairTexture = TextureDir + "/T_Hair.png";
    private static readonly string[] HairMaterials = { Root + "/M_Forgotten_Hair.mat", Root + "/M_Forgotten_Hair_Ghost.mat" };

    // Before the one-material-per-slot layout: renamed in place (GUIDs kept), so old references stay valid.
    private const string LegacyBodyPath = Root + "/M_Forgotten_Body_1_CLEAN.mat";
    private const string LegacyBootsPath = Root + "/M_Forgotten_Boots_Camel.mat";

    private const string StartingUniform = "Blue";
    private const string StartingBoots = "Camel";

    [MenuItem("IRON MAW/Player/Setup Outfits")]
    private static void Menu() => Debug.Log(Build());

    public static string Build()
    {
        var log = new System.Text.StringBuilder("[PlayerOutfitSetupBuilder] ");
        Directory.CreateDirectory(OutfitDir);

        OutfitCatalogSO catalog = BuildCatalog(log);
        (Material body, Material boots, Material face) = BuildMaterials(catalog, log);
        if (body == null || boots == null || face == null) return log.Append("ABORTED: slot materials missing").ToString();

        foreach (string model in Models) RemapModel(model, body, boots, face, log);
        Material coatPierce = BuildCoatPierce(body, catalog, log);
        WirePlayer(catalog, body, boots, face, coatPierce, log);
        WireBootstrapper(catalog, log);
        log.Append("wardrobe art: ").Append(WardrobeArtBuilder.Build()).Append(' '); // new pieces get their shop art
        AssetDatabase.SaveAssets();
        return log.Append("done. Next: IRON MAW/Player/Setup Death And Corpse.").ToString();
    }

    // ─── Pieces and catalog ──────────────────────────────────────────────────

    private static OutfitCatalogSO BuildCatalog(System.Text.StringBuilder log)
    {
        var uniforms = new List<OutfitPieceSO>();
        var boots = new List<OutfitPieceSO>();
        foreach (string path in Directory.GetFiles(TextureDir, "T_Body_*_Clean.png").Select(p => p.Replace('\\', '/')).OrderBy(p => p))
        {
            string name = Path.GetFileNameWithoutExtension(path)["T_Body_".Length..^"_Clean".Length];
            if (name.StartsWith("MONSTER")) continue;
            string stem = $"{TextureDir}/T_Body_{name}_";
            OutfitPieceSO uniform = Piece($"uniform.{name.ToLowerInvariant()}", OutfitSlot.Uniform, Tex(stem + "Clean.png"),
                Tex(stem + "Bloodied.png"), Tex(stem + "Torn.png"), Tex(stem + "NoArm.png"), log);
            uniform.EditorSetPortrait(MainColor(stem + "Clean.png", CoatMesh), MainColor(stem + "Clean.png", RespiratorMesh),
                ButtonColor(stem + "Clean.png"));
            uniforms.Add(uniform);
        }
        foreach (string path in Directory.GetFiles(TextureDir, "T_Boots_*.png").Select(p => p.Replace('\\', '/')).OrderBy(p => p))
        {
            string name = Path.GetFileNameWithoutExtension(path)["T_Boots_".Length..];
            if (name.StartsWith("MONSTER")) continue;
            boots.Add(Piece($"boots.{name.ToLowerInvariant()}", OutfitSlot.Boots, Tex(path), null, null, null, log));
        }

        var catalog = AssetDatabase.LoadAssetAtPath<OutfitCatalogSO>(CatalogPath);
        if (catalog == null)
        {
            catalog = ScriptableObject.CreateInstance<OutfitCatalogSO>();
            AssetDatabase.CreateAsset(catalog, CatalogPath);
        }
        catalog.EditorSet(
            Merge(catalog.Of(OutfitSlot.Uniform), uniforms, $"uniform.{StartingUniform.ToLowerInvariant()}"),
            Merge(catalog.Of(OutfitSlot.Boots), boots, $"boots.{StartingBoots.ToLowerInvariant()}"),
            catalog.Of(OutfitSlot.Face).ToArray());
        // Starters (index 0) are free: a price on them would only mislead the shop UI.
        foreach (OutfitSlot slot in new[] { OutfitSlot.Uniform, OutfitSlot.Boots, OutfitSlot.Face })
        {
            IReadOnlyList<OutfitPieceSO> pieces = catalog.Of(slot);
            for (int i = 0; i < pieces.Count; i++)
                if (pieces[i] != null && (i == 0 || slot == OutfitSlot.Face) && pieces[i].Price != 0)
                {
                    pieces[i].EditorSetPrice(0);
                    EditorUtility.SetDirty(pieces[i]);
                }
        }
        EditorUtility.SetDirty(catalog);
        log.Append($"catalog: {catalog.Of(OutfitSlot.Uniform).Count} uniforms, {catalog.Of(OutfitSlot.Boots).Count} boots; ");
        return catalog;
    }

    // Existing entries keep their index; new ones are appended; a fresh list starts with the starting piece.
    private static OutfitPieceSO[] Merge(IReadOnlyList<OutfitPieceSO> existing, List<OutfitPieceSO> found, string startingId)
    {
        var result = existing.Where(p => p != null).ToList();
        if (result.Count == 0)
        {
            OutfitPieceSO start = found.FirstOrDefault(p => p.Id == startingId);
            if (start != null) result.Add(start);
            else Debug.LogError($"[PlayerOutfitSetupBuilder] Starting piece {startingId} not found: index 0 is whatever sorts first.");
        }
        foreach (OutfitPieceSO piece in found)
            if (!result.Contains(piece)) result.Add(piece);
        return result.ToArray();
    }

    private static OutfitPieceSO Piece(string id, OutfitSlot slot, Texture2D clean, Texture2D bloodied, Texture2D torn, Texture2D noArm,
        System.Text.StringBuilder log)
    {
        string path = $"{OutfitDir}/Outfit_{id}.asset";
        var piece = AssetDatabase.LoadAssetAtPath<OutfitPieceSO>(path);
        if (piece == null)
        {
            piece = ScriptableObject.CreateInstance<OutfitPieceSO>();
            AssetDatabase.CreateAsset(piece, path);
            log.Append($"+{id} ");
        }
        if (clean == null) Debug.LogError($"[PlayerOutfitSetupBuilder] {id}: no clean texture.");
        if (slot == OutfitSlot.Uniform && (bloodied == null || torn == null || noArm == null))
            Debug.LogWarning($"[PlayerOutfitSetupBuilder] {id}: a damage texture is missing, the clean one stands in.");
        piece.EditorSetup(id, slot, clean, bloodied, torn, noArm);
        if (piece.Price == 0) piece.EditorSetPrice(DefaultPrice(id));
        if (piece.Perks.IsNeutral) SetDefaultPerks(id, piece.Perks);
        if (piece.Perks.IsHardNeutral) SetDefaultHardPerks(id, piece.Perks);
        if (id == "uniform.royalpurple" && piece.Perks.ExtraBeltSlots == 0) piece.Perks.EditorSetBelt(1); // phase 5 PLUS
        EditorUtility.SetDirty(piece);
        return piece;
    }

    private const string CigarettePackPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Consumable/CigarettePack.prefab";

    /// <summary>
    /// Bonus of a piece while worn (design 2026-12-07, phase 3 values 2026-12-08); filled only while the asset's perks are
    /// neutral, so tuning on the asset is kept. Keep the receipt lines (WardrobeArtBuilder.DefaultText) true.
    /// Hard bonuses (phase 4) are filled by SetDefaultHardPerks; the RoyalPurple belt slot (phase 5) is set in Piece().
    /// </summary>
    private static void SetDefaultPerks(string id, OutfitPerks perks)
    {
        switch (id)
        {
            case "uniform.brickred":
                var pack = AssetDatabase.LoadAssetAtPath<GameObject>(CigarettePackPath);
                HeldItemBase item = pack != null ? pack.GetComponent<HeldItemBase>() : null;
                if (item == null) Debug.LogError($"[PlayerOutfitSetupBuilder] {id}: no HeldItemBase cigarette pack at {CigarettePackPath}.");
                perks.EditorSet(0, 1f, 1.4f, item);
                break;
            case "boots.safetyorange": perks.EditorSet(15, 1f, 1f, null); break;
            case "boots.oxblood": perks.EditorSet(0, 0.85f, 1f, null); break;
        }
    }

    /// <summary>
    /// Phase-4 hard bonuses (user values 2026-12-08), filled only while the asset's hard perks are neutral.
    /// SignalYellow: coat through fog; RoyalPurple: +25 % damage taken (its belt slot is set in Piece());
    /// Executive: weight penalty x0.4, monster attention x1.3.
    /// </summary>
    private static void SetDefaultHardPerks(string id, OutfitPerks perks)
    {
        switch (id)
        {
            case "uniform.signalyellow": perks.EditorSetHard(true, 1f, 1f, 1f); break;
            case "uniform.royalpurple": perks.EditorSetHard(false, 1.25f, 1f, 1f); break;
            case "boots.executive": perks.EditorSetHard(false, 1f, 0.4f, 1.3f); break;
        }
    }

    private static Texture2D Tex(string path) => AssetDatabase.LoadAssetAtPath<Texture2D>(path);

    // ─── Meta shop ───────────────────────────────────────────────────────────

    private const string PersistentPath = "Assets/_AlexAvgurenok/Scenes/Persistent.unity";

    /// <summary>Sovereign price of a new piece (design 2026-12-07). Starters are free whatever the asset says.</summary>
    private static int DefaultPrice(string id) => id switch
    {
        "uniform.royalpurple" => 310,
        "boots.executive" => 285,
        _ when id.StartsWith("uniform.") => 125,
        _ when id.StartsWith("boots.") => 105,
        _ => 0,
    };

    /// <summary>Puts the catalog into Bootstrapper._metaShops in Persistent.unity (opened additively unless already open).</summary>
    private static void WireBootstrapper(OutfitCatalogSO catalog, System.Text.StringBuilder log)
    {
        Scene scene = SceneManager.GetSceneByPath(PersistentPath);
        bool wasOpen = scene.IsValid() && scene.isLoaded;
        if (!wasOpen) scene = EditorSceneManager.OpenScene(PersistentPath, OpenSceneMode.Additive);
        try
        {
            MonoBehaviour bootstrapper = scene.GetRootGameObjects()
                .SelectMany(g => g.GetComponentsInChildren<MonoBehaviour>(true))
                .FirstOrDefault(m => m != null && m.GetType().Name == "Bootstrapper");
            if (bootstrapper == null)
            {
                Debug.LogError("[PlayerOutfitSetupBuilder] No Bootstrapper in Persistent.unity: the wallet has no outfit shop.");
                return;
            }
            var so = new SerializedObject(bootstrapper);
            SerializedProperty list = so.FindProperty("_metaShops");
            if (list == null)
            {
                Debug.LogError("[PlayerOutfitSetupBuilder] Bootstrapper has no _metaShops field.");
                return;
            }
            for (int i = 0; i < list.arraySize; i++)
                if (list.GetArrayElementAtIndex(i).objectReferenceValue == catalog)
                {
                    log.Append("bootstrapper: shop already listed; ");
                    return;
                }
            list.arraySize++;
            list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = catalog;
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            log.Append("bootstrapper: outfit shop added; ");
        }
        finally
        {
            if (!wasOpen) EditorSceneManager.CloseScene(scene, true);
        }
    }

    // ─── Menu ID-photo colors ────────────────────────────────────────────────

    private const string CoatMesh = "Coat_clean";
    private const string RespiratorMesh = "Respirator";

    /// <summary>
    /// The dominant color of one model part on a texture: every texel its UV triangles cover, bucketed at 4 bits per
    /// channel; the fullest bucket's mean wins (fabric, not the buttons, seams or dirt). Reads the PNG file, so the
    /// texture needs no Read/Write flag.
    /// </summary>
    public static Color32 MainColor(string texturePath, string meshName)
    {
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(Models[0]);
        Mesh mesh = model != null
            ? model.GetComponentsInChildren<SkinnedMeshRenderer>(true).FirstOrDefault(r => r.name == meshName)?.sharedMesh
            : null;
        var tex = new Texture2D(2, 2);
        if (mesh == null || !tex.LoadImage(File.ReadAllBytes(texturePath)))
        {
            Debug.LogError($"[PlayerOutfitSetupBuilder] Cannot sample {meshName} on {texturePath}: mesh or texture missing. Default kept.");
            Object.DestroyImmediate(tex);
            return meshName == CoatMesh ? new Color32(156, 138, 108, 255) : new Color32(36, 36, 44, 255);
        }

        int w = tex.width, h = tex.height;
        Color32[] px = tex.GetPixels32();
        Object.DestroyImmediate(tex);
        var covered = new bool[w * h];
        Vector2[] uv = mesh.uv;
        int[] tris = mesh.triangles;
        for (int t = 0; t < tris.Length; t += 3)
        {
            Vector2 a = Scale(uv[tris[t]]), b = Scale(uv[tris[t + 1]]), c = Scale(uv[tris[t + 2]]);
            int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x)))), x1 = Mathf.Min(w - 1, Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x))));
            int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y)))), y1 = Mathf.Min(h - 1, Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y))));
            for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                if (Inside(new Vector2(x + 0.5f, y + 0.5f), a, b, c)) covered[y * w + x] = true;
        }

        var buckets = new Dictionary<int, (int n, long r, long g, long b)>();
        for (int i = 0; i < px.Length; i++)
        {
            if (!covered[i]) continue;
            Color32 p = px[i];
            int key = (p.r >> 4) << 8 | (p.g >> 4) << 4 | p.b >> 4;
            buckets.TryGetValue(key, out var acc);
            buckets[key] = (acc.n + 1, acc.r + p.r, acc.g + p.g, acc.b + p.b);
        }
        if (buckets.Count == 0)
        {
            Debug.LogError($"[PlayerOutfitSetupBuilder] {meshName} covers no texel of {texturePath}. Default kept.");
            return meshName == CoatMesh ? new Color32(156, 138, 108, 255) : new Color32(36, 36, 44, 255);
        }
        var best = buckets.Values.OrderByDescending(v => v.n).First();
        return new Color32((byte)(best.r / best.n), (byte)(best.g / best.n), (byte)(best.b / best.n), 255);

        Vector2 Scale(Vector2 v) => new(v.x * w, v.y * h);
    }

    // The coat-front button cluster on the body texture (pixels, top-down, 256 px layout): fabric + 5 buttons only.
    private static readonly RectInt ButtonArea = new(66, 140, 18, 26);

    /// <summary>The buttons' color: inside ButtonArea, the commonest 4-bit bucket of texels far from the fabric color.</summary>
    public static Color32 ButtonColor(string texturePath)
    {
        var fallback = new Color32(222, 182, 62, 255);
        var tex = new Texture2D(2, 2);
        if (!tex.LoadImage(File.ReadAllBytes(texturePath)) || tex.width != 256 || tex.height != 256)
        {
            Debug.LogError($"[PlayerOutfitSetupBuilder] {texturePath}: unreadable or not 256x256, button color not sampled. Default kept.");
            Object.DestroyImmediate(tex);
            return fallback;
        }
        Color32[] px = tex.GetPixels32();
        Object.DestroyImmediate(tex);

        var area = new List<Color32>();
        for (int y = ButtonArea.yMin; y < ButtonArea.yMax; y++)
        for (int x = ButtonArea.xMin; x < ButtonArea.xMax; x++)
            area.Add(px[(255 - y) * 256 + x]); // texture rows run bottom-up
        Color32 fabric = Dominant(area);
        var far = area.Where(p => Mathf.Abs(p.r - fabric.r) + Mathf.Abs(p.g - fabric.g) + Mathf.Abs(p.b - fabric.b) > 90).ToList();
        if (far.Count == 0)
        {
            Debug.LogError($"[PlayerOutfitSetupBuilder] {texturePath}: no buttons found in {ButtonArea}. Default kept.");
            return fallback;
        }
        return Dominant(far);
    }

    // Mean of the fullest 4-bit-per-channel bucket.
    private static Color32 Dominant(List<Color32> colors)
    {
        var best = colors.GroupBy(p => (p.r >> 4) << 8 | (p.g >> 4) << 4 | p.b >> 4).OrderByDescending(g => g.Count()).First();
        return new Color32((byte)best.Average(p => p.r), (byte)best.Average(p => p.g), (byte)best.Average(p => p.b), 255);
    }

    private static bool Inside(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        float d1 = Cross(p, a, b), d2 = Cross(p, b, c), d3 = Cross(p, c, a);
        bool neg = d1 < 0f || d2 < 0f || d3 < 0f, pos = d1 > 0f || d2 > 0f || d3 > 0f;
        return !(neg && pos);
    }

    private static float Cross(Vector2 p, Vector2 a, Vector2 b) => (p.x - b.x) * (a.y - b.y) - (a.x - b.x) * (p.y - b.y);

    // ─── Materials ───────────────────────────────────────────────────────────

    private static (Material, Material, Material) BuildMaterials(OutfitCatalogSO catalog, System.Text.StringBuilder log)
    {
        Material body = RenameOnce(LegacyBodyPath, BodyPath, log);
        Material boots = RenameOnce(LegacyBootsPath, BootsPath, log);
        Material face = AssetDatabase.LoadAssetAtPath<Material>(FacePath);
        SetBase(body, catalog.Get(OutfitSlot.Uniform, 0)?.Texture);
        SetBase(boots, catalog.Get(OutfitSlot.Boots, 0)?.Texture);

        Texture2D hair = Tex(HairTexture);
        if (hair == null) Debug.LogError($"[PlayerOutfitSetupBuilder] {HairTexture} missing: hair keeps its texture.");
        foreach (string path in HairMaterials) SetBase(AssetDatabase.LoadAssetAtPath<Material>(path), hair);
        return (body, boots, face);
    }

    private static Material RenameOnce(string legacyPath, string path, System.Text.StringBuilder log)
    {
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material != null) return material;
        string error = AssetDatabase.RenameAsset(legacyPath, Path.GetFileNameWithoutExtension(path));
        if (!string.IsNullOrEmpty(error))
        {
            Debug.LogError($"[PlayerOutfitSetupBuilder] Rename {legacyPath} -> {path}: {error}");
            return null;
        }
        log.Append($"{Path.GetFileName(legacyPath)} -> {Path.GetFileName(path)}; ");
        return AssetDatabase.LoadAssetAtPath<Material>(path);
    }

    private const string CoatPiercePath = Root + "/M_Forgotten_CoatPierce.mat";
    private const string FogPierceShader = "IRON MAW/PSX Lit Fog Pierce";
    private static readonly string[] CoatMeshes = { "Coat_clean", "Coat_torn", "Coat_NoArmL" };
    // First-build emission (x coat texture): a faint hi-vis glow; tuned on the asset afterwards, the builder keeps it.
    private static readonly Color DefaultCoatEmission = new(0.15f, 0.15f, 0.15f, 1f);

    /// <summary>
    /// M_Forgotten_CoatPierce: the body material's properties on the Fog Pierce shader (drawn after the fog), used by
    /// ForgottenAppearance on the coat meshes while a CoatPiercesFog piece (SignalYellow) is worn. Re-synced from the
    /// body each run; emission (color, on) survives so tuning on the asset is kept. A real asset, so the variant ships.
    /// </summary>
    private static Material BuildCoatPierce(Material body, OutfitCatalogSO catalog, System.Text.StringBuilder log)
    {
        Shader shader = Shader.Find(FogPierceShader);
        if (shader == null)
        {
            Debug.LogError($"[PlayerOutfitSetupBuilder] Shader '{FogPierceShader}' not found: SignalYellow coat will fog like the rest.");
            return null;
        }

        var material = AssetDatabase.LoadAssetAtPath<Material>(CoatPiercePath);
        bool created = material == null;
        Color emission = created ? DefaultCoatEmission : material.GetColor("_EmissionColor");
        if (created)
        {
            material = new Material(shader) { name = Path.GetFileNameWithoutExtension(CoatPiercePath) };
            AssetDatabase.CreateAsset(material, CoatPiercePath);
        }
        material.shader = shader;
        material.CopyPropertiesFromMaterial(body);
        // Opaque alpha 1 - 0.5 * 0.25 = 0.875: the Ink Edges "re-ink after pierce" marker (never foliage 0.25..0.75).
        material.SetFloat("_InkFoliage", 0.25f);
        material.DisableKeyword("_INKFOLIAGE_ON"); // [Toggle] without a shader keyword: keep InvalidKeywords clean
        material.SetFloat("_EmissionEnabled", 1f);
        material.EnableKeyword("_EMISSION");
        material.SetColor("_EmissionColor", emission);
        Texture2D yellow = FindCoatPierceTexture(catalog);
        if (yellow != null) { material.mainTexture = yellow; material.SetTexture("_EmissionMap", yellow); }
        EditorUtility.SetDirty(material);
        log.Append(created ? "coat pierce material created; " : "coat pierce material synced; ");
        return material;
    }

    // Base/emission map of the asset = the first CoatPiercesFog uniform's clean texture (runtime repaints per character).
    private static Texture2D FindCoatPierceTexture(OutfitCatalogSO catalog)
    {
        foreach (OutfitPieceSO piece in catalog.Of(OutfitSlot.Uniform))
            if (piece != null && piece.Perks != null && piece.Perks.CoatPiercesFog) return piece.TextureFor(ForgottenDamageState.Clean);
        return null;
    }

    // Also drops the stale _MainTex (PSX Lit has none; old materials kept pointing at retired textures).
    private static void SetBase(Material material, Texture2D texture)
    {
        if (material == null || texture == null) return;
        material.mainTexture = texture;
        var so = new SerializedObject(material);
        SerializedProperty envs = so.FindProperty("m_SavedProperties.m_TexEnvs");
        for (int i = 0; i < envs.arraySize; i++)
        {
            SerializedProperty entry = envs.GetArrayElementAtIndex(i);
            if (entry.FindPropertyRelative("first").stringValue != "_MainTex") continue;
            entry.FindPropertyRelative("second.m_Texture").objectReferenceValue = null;
        }
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(material);
    }

    // ─── Models ──────────────────────────────────────────────────────────────

    private static void RemapModel(string path, Material body, Material boots, Material face, System.Text.StringBuilder log)
    {
        if (AssetImporter.GetAtPath(path) is not ModelImporter importer)
        {
            Debug.LogError($"[PlayerOutfitSetupBuilder] No model importer at {path}.");
            return;
        }

        int changed = 0;
        foreach (KeyValuePair<AssetImporter.SourceAssetIdentifier, Object> pair in importer.GetExternalObjectMap())
        {
            if (pair.Key.type != typeof(Material) || pair.Value is not Material current) continue;
            Material target = current.name.StartsWith("M_Forgotten_Body") ? body
                : current.name.StartsWith("M_Forgotten_Boots") ? boots
                : current.name == face.name ? face : null;
            if (target == null || target == current) continue;
            importer.AddRemap(pair.Key, target);
            changed++;
        }

        foreach (KeyValuePair<AssetImporter.SourceAssetIdentifier, Object> pair in importer.GetExternalObjectMap())
            if (pair.Key.type == typeof(Material) && pair.Value == null)
                Debug.LogError($"[PlayerOutfitSetupBuilder] {path}: source material '{pair.Key.name}' remaps to a missing asset; set it by hand.");

        if (changed == 0) return;
        importer.SaveAndReimport();
        log.Append($"{Path.GetFileName(path)}: {changed} remaps; ");
    }

    // ─── Player prefab ───────────────────────────────────────────────────────

    private static void WirePlayer(OutfitCatalogSO catalog, Material body, Material boots, Material face, Material coatPierce,
        System.Text.StringBuilder log)
    {
        GameObject root = PrefabUtility.LoadPrefabContents(PlayerPath);
        try
        {
            var look = root.GetComponentInChildren<ForgottenAppearance>(true);
            if (look == null)
            {
                Debug.LogError("[PlayerOutfitSetupBuilder] No ForgottenAppearance on Player.prefab.");
                return;
            }
            look.EditorSetMaterials(catalog, body, boots, face);
            var coats = new System.Collections.Generic.List<Renderer>();
            foreach (Renderer r in look.GetComponentsInChildren<Renderer>(true))
                if (System.Array.IndexOf(CoatMeshes, r.name) >= 0) coats.Add(r);
            if (coats.Count != CoatMeshes.Length)
                Debug.LogError($"[PlayerOutfitSetupBuilder] Player.prefab: found {coats.Count}/{CoatMeshes.Length} coat renderers ({string.Join(",", CoatMeshes)}).");
            look.EditorSetCoatPierce(coatPierce, coats.ToArray());
            EditorUtility.SetDirty(look);

            var sync = look.GetComponent<PlayerOutfitSync>() ?? look.gameObject.AddComponent<PlayerOutfitSync>();
            var syncSo = new SerializedObject(sync);
            syncSo.FindProperty("_appearance").objectReferenceValue = look;
            syncSo.ApplyModifiedPropertiesWithoutUndo();

            var container = root.GetComponent<PlayerComponentsContainer>();
            var containerSo = new SerializedObject(container);
            containerSo.FindProperty("_outfit").objectReferenceValue = sync;
            containerSo.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(root, PlayerPath);
            log.Append("Player wired (appearance, PlayerOutfitSync, container); ");
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }
}
