using Unity.Scripting.LifecycleManagement;
using Avgurenok.UI;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Retro look for the overlay menus (Shaders/UI/RetroUI.cginc): materials and their assignment.
/// Tuning lives in the .mat assets; Ensure only creates missing ones and fixes shader/atlas, never overwrites tuning.
/// Menu text and images use the RetroGrid half/full pixel; the loading screen sits on its own 640x360 grid,
/// so its cells are 0.75 RetroGrid pixel (= its integer canvas factor) and its VGA glyphs stay whole.
/// </summary>
[NoAutoStaticsCleanup]
public static class RetroUILook
{
    public const string ImageMaterialPath = PaperUIKit.TextureFolder + "/UI_Retro.mat";
    /// <summary>Point-filtered pixel icons (check mark, fullscreen): already pixel art, a coarse cell erases them.</summary>
    public const string IconMaterialPath = PaperUIKit.TextureFolder + "/UI_RetroIcon.mat";
    /// <summary>Sheet paper and its shadow: cell-rasterized edges (RetroCellQuad), so tilted sheets get coarse stairs.</summary>
    public const string PaperMaterialPath = PaperUIKit.TextureFolder + "/UI_RetroPaper.mat";
    /// <summary>Main menu desk: dark grey that must still dither, so the dark knee is near 0; 12 levels keep it quiet.</summary>
    public const string DeskMaterialPath = PaperUIKit.TextureFolder + "/UI_RetroDesk.mat";
    public const string InkMaterialPath = PaperUIKit.TextureFolder + "/PaperInk_Retro.mat";
    public const string LoadingImageMaterialPath = PaperUIKit.TextureFolder + "/LoadingUI_Retro.mat";
    public const string LoadingInkMaterialPath = PaperUIKit.TextureFolder + "/LoadingInk_Retro.mat";
    /// <summary>Wardrobe pixel art (user 2026-12-08): a softer retro pass than the menu - 0.75 cells, half the dither.</summary>
    public const string WardrobeArtMaterialPath = PaperUIKit.TextureFolder + "/UI_RetroWardrobe.mat";
    /// <summary>Wardrobe strings and ropes: as the art but native sampling, so thin swaying strips never break.</summary>
    public const string WardrobeRopeMaterialPath = PaperUIKit.TextureFolder + "/UI_RetroWardrobeRope.mat";
    /// <summary>Wardrobe tags and receipt: cell-clipped like the sheets (needs RetroCellQuad), finer 0.75 stairs.</summary>
    public const string WardrobePaperMaterialPath = PaperUIKit.TextureFolder + "/UI_RetroWardrobePaper.mat";

    private const string ImageShaderName = "IRON MAW/UI/Retro Default";
    private const string InkShaderName = "IRON MAW/UI/Retro Ink SDF";
    private const float LoadingCellScale = 270f / 360f;

    private static readonly int SnapScale = Shader.PropertyToID("_RetroSnapScale");
    private static readonly int SampleScale = Shader.PropertyToID("_RetroSampleScale");
    private static readonly int DitherScale = Shader.PropertyToID("_RetroDitherScale");

    public static Material ImageMaterial => AssetDatabase.LoadAssetAtPath<Material>(ImageMaterialPath);
    public static Material DeskMaterial => AssetDatabase.LoadAssetAtPath<Material>(DeskMaterialPath);
    public static Material PaperMaterial => AssetDatabase.LoadAssetAtPath<Material>(PaperMaterialPath);
    public static Material IconMaterial => AssetDatabase.LoadAssetAtPath<Material>(IconMaterialPath);
    public static Material InkMaterial => AssetDatabase.LoadAssetAtPath<Material>(InkMaterialPath);
    public static Material LoadingImageMaterial => AssetDatabase.LoadAssetAtPath<Material>(LoadingImageMaterialPath);
    public static Material LoadingInkMaterial => AssetDatabase.LoadAssetAtPath<Material>(LoadingInkMaterialPath);
    public static Material WardrobeArtMaterial => AssetDatabase.LoadAssetAtPath<Material>(WardrobeArtMaterialPath);
    public static Material WardrobeRopeMaterial => AssetDatabase.LoadAssetAtPath<Material>(WardrobeRopeMaterialPath);
    public static Material WardrobePaperMaterial => AssetDatabase.LoadAssetAtPath<Material>(WardrobePaperMaterialPath);

    public static void EnsureMaterials()
    {
        Shader imageShader = FindShader(ImageShaderName);
        Shader inkShader = FindShader(InkShaderName);
        Material sourceInk = PaperUIKit.InkMaterial
            ?? throw new System.InvalidOperationException($"No {PaperUIKit.InkMaterialPath}: run PaperUIKit.EnsureTextures first.");

        // Pictures sample at 2 RetroGrid px (user: clearly pixelated), dither at 1 (2 was too coarse); edges at 0.5.
        EnsureImage(ImageMaterialPath, imageShader, 0.5f, 2f, 1f);
        EnsureImage(PaperMaterialPath, imageShader, 0.5f, 2f, 1f, cellClip: true);
        EnsureImage(DeskMaterialPath, imageShader, 0.5f, 2f, 1f, onCreate: desk =>
        {
            desk.SetFloat("_RetroDarkKnee", 0.01f);
            desk.SetFloat("_RetroColorLevels", 12f);
        });
        EnsureImage(IconMaterialPath, imageShader, 0.5f, 0.5f, 1f); // 32 px icons at 44 px: 4 px cells mangled them
        EnsureImage(LoadingImageMaterialPath, imageShader, LoadingCellScale, 1f, 1f);
        // Wardrobe (user 2026-12-08: crisp art felt "from another game", the menu's 2 px pass mangled it).
        System.Action<Material> softDither = m =>
        {
            m.SetFloat("_RetroColorLevels", 16f);
            m.SetFloat("_RetroAlphaLevels", 8f);
        };
        EnsureImage(WardrobeArtMaterialPath, imageShader, 0.5f, 0.75f, 0.75f, onCreate: softDither);
        EnsureImage(WardrobeRopeMaterialPath, imageShader, 0.5f, 0.5f, 0.75f, onCreate: softDither);
        EnsureImage(WardrobePaperMaterialPath, imageShader, 0.5f, 2f, 1f, cellClip: true,
            onCreate: m => m.SetFloat("_RetroClipScale", 0.75f));
        EnsureInk(InkMaterialPath, inkShader, sourceInk, cellScale: null);
        EnsureInk(LoadingInkMaterialPath, inkShader, sourceInk, LoadingCellScale);
        AssetDatabase.SaveAssets();
    }

    /// <summary>
    /// Default-material (or already retro) Images/RawImages and paper-ink texts under root get the retro materials;
    /// point-filtered RawImages get the icon one. Anything with another material is left alone.
    /// Returns the number of changed graphics.
    /// </summary>
    public static int Apply(Transform root, Material image, Material ink, Material icon)
    {
        Material paperInk = PaperUIKit.InkMaterial;
        Material defaultUi = Graphic.defaultGraphicMaterial;
        int changed = 0;
        Material paper = PaperMaterial;
        foreach (Graphic graphic in root.GetComponentsInChildren<Graphic>(true))
        {
            if (graphic is RawImage && graphic.name == "Desk")
            {
                if (graphic.material == DeskMaterial) continue;
                graphic.material = DeskMaterial;
                EditorUtility.SetDirty(graphic);
                changed++;
                continue;
            }

            if (IsPaperPiece(graphic))
            {
                bool dirty = graphic.material != paper;
                graphic.material = paper;
                if (!graphic.TryGetComponent(out RetroCellQuad _)) { graphic.gameObject.AddComponent<RetroCellQuad>(); dirty = true; }
                if (!dirty) continue;
                EditorUtility.SetDirty(graphic.gameObject);
                changed++;
                continue;
            }

            bool retroImage = graphic.material == defaultUi || graphic.material == image || graphic.material == icon;
            switch (graphic)
            {
                case TMP_Text text when text.fontSharedMaterial == paperInk:
                    text.fontSharedMaterial = ink;
                    break;
                // Explicit != null: a property pattern doesn't see Unity's fake null (empty desk RawImage).
                case RawImage raw when retroImage && raw.texture != null && raw.texture.filterMode == FilterMode.Point:
                    if (graphic.material == icon) continue;
                    graphic.material = icon;
                    break;
                case Image or RawImage when retroImage:
                    if (graphic.material == image) continue;
                    graphic.material = image;
                    break;
                default:
                    continue;
            }
            EditorUtility.SetDirty(graphic);
            changed++;
        }
        return changed;
    }

    // PaperUIKit.PaperPiece: "Shadow" Image + "Paper" RawImage under a PaperSheetView.
    private static bool IsPaperPiece(Graphic graphic) =>
        graphic is Image or RawImage && graphic.name is "Paper" or "Shadow" or "FolderTab"
        && graphic.transform.parent != null && graphic.transform.parent.TryGetComponent(out PaperSheetView _);

    private static void EnsureImage(string path, Shader shader, float snapScale, float sampleScale, float ditherScale,
        bool cellClip = false, System.Action<Material> onCreate = null)
    {
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            mat = new Material(shader) { name = System.IO.Path.GetFileNameWithoutExtension(path) };
            SetCells(mat, snapScale, sampleScale, ditherScale);
            mat.SetFloat("_RetroCellClip", cellClip ? 1f : 0f);
            onCreate?.Invoke(mat);
            AssetDatabase.CreateAsset(mat, path);
        }
        mat.shader = shader;
        EditorUtility.SetDirty(mat);
    }

    private static void EnsureInk(string path, Shader shader, Material sourceInk, float? cellScale)
    {
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            // Copy first: TMP keeps atlas size, gradient scale and ratios as material properties.
            mat = new Material(sourceInk) { name = System.IO.Path.GetFileNameWithoutExtension(path) };
            mat.shader = shader;
            mat.shaderKeywords = System.Array.Empty<string>();
            if (cellScale is float scale)
            {
                // Loading: glyph pixels already sit on the cells; a dilate fills the counters, a dithered edge degrades.
                SetCells(mat, scale, scale, scale);
                mat.SetFloat("_RetroInkDilate", 0f);
                mat.SetFloat("_RetroInkSoftness", 0.5f);
                mat.SetFloat("_RetroAlphaLevels", 3f);
                mat.SetFloat("_RetroColorLevels", 8f);
            }
            AssetDatabase.CreateAsset(mat, path);
        }
        mat.shader = shader;
        mat.SetTexture(ShaderUtilities.ID_MainTex, sourceInk.GetTexture(ShaderUtilities.ID_MainTex));
        EditorUtility.SetDirty(mat);
    }

    private static void SetCells(Material mat, float snap, float sample, float dither)
    {
        mat.SetFloat(SnapScale, snap);
        mat.SetFloat(SampleScale, sample);
        mat.SetFloat(DitherScale, dither);
    }

    private static Shader FindShader(string name) =>
        Shader.Find(name) ?? throw new System.InvalidOperationException($"Shader '{name}' not found (compile error?).");
}
