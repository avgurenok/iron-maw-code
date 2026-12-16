using System.Linq;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using VolumetricFogAndMist2;

/// <summary>
/// Render order setup. Idempotent.
///   1. Volumetric Fog 2 moves AFTER the transparents (AfterRenderingTransparents), so smoke, snow, ice and blood are
///      fogged like everything else instead of being drawn unfogged on top of the haze.
///   2. Black Hole Distortion follows the fog (its lens needs the fogged frame).
///   3. FogPierceRendererFeature (added to Web_Renderer) draws materials of "IRON MAW/PSX Lit Fog Pierce" right after
///      the fog. Those materials stay readable through haze: Owl FACE (the body keeps the regular PSX Lit and fogs),
///      Hunter body, face and hair. Opaque, unlit.
///   4. Fog split (<see cref="SetupFogSplit"/>): VF2 depth peeling around dense PSX Lit Particles, so smoke hides the
///      fog beams behind it while the fog in front still covers it.
/// </summary>
public static class FogPierceSetupBuilder
{
    private const string WebRendererPath = "Assets/_AlexAvgurenok/Settings/URP/Web_Renderer.asset";
    private const string GameScenePath = "Assets/_AlexAvgurenok/Scenes/Game.unity";
    private const string ShaderName = "IRON MAW/PSX Lit Fog Pierce";
    private const int FogEvent = 500; // RenderPassEvent.AfterRenderingTransparents

    /// <summary>Materials that shine through the fog. Also used by HunterBodyBuilder after it recopies a material.</summary>
    internal static readonly string[] PierceMaterials =
    {
        "Assets/_AlexAvgurenok/Materials&Textures/Owl/M_Owl_Face.mat",
        "Assets/_AlexAvgurenok/Materials&Textures/PLAYER_(forgotten)/M_Hunter_Body.mat",
        "Assets/_AlexAvgurenok/Materials&Textures/PLAYER_(forgotten)/M_Hunter_Face.mat",
        "Assets/_AlexAvgurenok/Materials&Textures/PLAYER_(forgotten)/M_Hunter_Hair.mat",
    };

    [MenuItem("IRON MAW/Rendering/Setup Fog Pierce")]
    private static void Menu() => Debug.Log(Build());

    public static string Build()
    {
        var log = new System.Text.StringBuilder();
        SetupRenderer(log);
        SetupMaterials(log);
        SetupFogSplit(log);
        AssetDatabase.SaveAssets();
        return log.ToString();
    }

    internal static void Apply(Material mat)
    {
        Shader shader = Shader.Find(ShaderName);
        if (shader == null) throw new System.InvalidOperationException($"Shader '{ShaderName}' not found");
        mat.shader = shader;
        mat.SetFloat("_Surface", 0f); // opaque: the old see-through-fog hack was a Transparent surface
        Avgurenok.Editor.PSXMaterialConverter.SyncKeywords(mat);
        EditorUtility.SetDirty(mat);
    }

    private static void SetupRenderer(System.Text.StringBuilder log)
    {
        var data = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(WebRendererPath);
        if (data == null)
        {
            log.Append("⚠️ Web_Renderer not found; ");
            return;
        }

        var feature = data.rendererFeatures.OfType<FogPierceRendererFeature>().FirstOrDefault();
        if (feature == null)
        {
            feature = ScriptableObject.CreateInstance<FogPierceRendererFeature>();
            feature.name = "Fog Pierce";
            AddFeature(data, feature);
            log.Append("FogPierceRendererFeature added to Web_Renderer; ");
        }

        var featureSo = new SerializedObject(feature);
        featureSo.FindProperty("_passEvent").intValue = FogEvent + 2; // after the black hole lens (FogEvent + 1)
        featureSo.ApplyModifiedPropertiesWithoutUndo();

        // Fog after the transparents, the black hole lens right behind it.
        foreach (ScriptableRendererFeature f in data.rendererFeatures)
        {
            if (f == null) continue;
            var fso = new SerializedObject(f);
            SerializedProperty evt = fso.FindProperty("renderPassEvent");
            SerializedProperty order = fso.FindProperty("renderPassEventOrder");
            if (f.GetType().Name == "VolumetricFogRenderFeature" && evt != null && order != null)
            {
                evt.intValue = FogEvent;
                order.intValue = FogEvent;
                fso.ApplyModifiedPropertiesWithoutUndo();
                log.Append("fog event = AfterRenderingTransparents; ");
            }
            else if (f is BlackHoleDistortionFeature)
            {
                // The lens pass runs at +1 (501): after the fog (500) but BEFORE FogPierce (502). The lens warps a color
                // copy; if that copy already held the black core, the lens would smear it into a dome around the head.
                fso.FindProperty("_afterEvent").intValue = FogEvent;
                fso.ApplyModifiedPropertiesWithoutUndo();
                log.Append("black hole lens after fog; ");
            }
        }

        EditorUtility.SetDirty(data);
    }

    private static void SetupMaterials(System.Text.StringBuilder log)
    {
        foreach (string path in PierceMaterials)
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                log.Append($"⚠️ missing {path}; ");
                continue;
            }
            Apply(mat);
        }
        log.Append("Owl face + Hunter materials on the Fog Pierce shader; ");
    }

    /// <summary>
    /// Step 4: VF2 depth peeling, so smoke hides the fog beams BEHIND it. The fog composites after the transparents up to
    /// the OPAQUE depth, so without a split the headlight beam behind the Carrier smoke was laid over the smoke.
    ///   - Web_Renderer gets VF2's DepthRenderPrePassFeature, drawing the material's own passes (patched to the
    ///     "FogSplitDepth" tag only: PSX Lit Particles, alpha-clipped) into the custom depth;
    ///   - the Game.unity fog manager: transparent layers = all (the tag filters), depth peeling on. VF2 then draws the fog
    ///     behind that depth before the transparents (AfterRenderingSkybox) and the fog in front of it at FogEvent;
    ///   - every fog profile: distant fog transparency support ON, so the distant fog goes into VF2's light buffers in the
    ///     right order (behind smoke: distant, volumetric, smoke; in front: volumetric). Off, its own DrawMesh at queue 2999
    ///     lands OVER the back volumetric layer and its lighter color rims the smoke. Needs the DistantFog.shader alpha
    ///     blend patch (stock alpha = a^2: far objects lost fog and their dither pattern showed);
    ///   - every PSX Lit Particles material: SyncKeywords enables the FogSplitDepth pass (Alpha blend, cutoff > 0).
    /// </summary>
    private static void SetupFogSplit(System.Text.StringBuilder log)
    {
        var data = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(WebRendererPath);
        if (data != null)
        {
            var prepass = data.rendererFeatures.OfType<DepthRenderPrePassFeature>().FirstOrDefault();
            if (prepass == null)
            {
                prepass = ScriptableObject.CreateInstance<DepthRenderPrePassFeature>();
                prepass.name = "VF2 Fog Split Depth";
                AddFeature(data, prepass);
                log.Append("DepthRenderPrePassFeature added to Web_Renderer; ");
            }
            prepass.useOptimizedDepthOnlyShader = false; // the optimized shader writes whole particle quads
            EditorUtility.SetDirty(prepass);
            EditorUtility.SetDirty(data);
        }

        int profiles = 0;
        foreach (string guid in AssetDatabase.FindAssets("t:VolumetricFogProfile", new[] { "Assets/_AlexAvgurenok/Settings" }))
        {
            var profile = AssetDatabase.LoadAssetAtPath<VolumetricFogProfile>(AssetDatabase.GUIDToAssetPath(guid));
            if (profile == null || profile.distantFogTransparencySupport) continue;
            profile.distantFogTransparencySupport = true;
            EditorUtility.SetDirty(profile);
            profiles++;
        }
        log.Append($"distant fog transparency support turned on for {profiles} profile(s); ");

        int particles = 0;
        foreach (string guid in AssetDatabase.FindAssets("t:Material", new[] { "Assets/_AlexAvgurenok" }))
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid));
            if (mat == null || mat.shader == null || mat.shader.name != "IRON MAW/PSX Lit Particles") continue;
            Avgurenok.Editor.PSXLitParticlesShaderGUI.SyncKeywords(mat);
            EditorUtility.SetDirty(mat);
            particles++;
        }
        log.Append($"{particles} particle material(s) synced; ");

        Scene scene = SceneManager.GetSceneByPath(GameScenePath);
        bool wasOpen = scene.IsValid() && scene.isLoaded;
        if (!wasOpen) scene = EditorSceneManager.OpenScene(GameScenePath, OpenSceneMode.Additive);
        try
        {
            VolumetricFogManager manager = scene.GetRootGameObjects()
                .SelectMany(g => g.GetComponentsInChildren<VolumetricFogManager>(true))
                .FirstOrDefault();
            if (manager == null)
            {
                Debug.LogError("[FogPierceSetupBuilder] No VolumetricFogManager in Game.unity: fog split not set up.");
                return;
            }
            manager.includeTransparent = ~0;
            manager.includeSemiTransparent = 0;
            manager.depthPeeling = true;
            EditorUtility.SetDirty(manager);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            log.Append("fog manager: depth peeling on; ");
        }
        finally
        {
            if (!wasOpen) EditorSceneManager.CloseScene(scene, true);
        }
    }

    private static void AddFeature(UniversalRendererData data, ScriptableRendererFeature feature)
    {
        AssetDatabase.AddObjectToAsset(feature, data);
        AssetDatabase.TryGetGUIDAndLocalFileIdentifier(feature, out _, out long localId);
        var so = new SerializedObject(data);
        SerializedProperty features = so.FindProperty("m_RendererFeatures");
        SerializedProperty map = so.FindProperty("m_RendererFeatureMap");
        features.arraySize++;
        features.GetArrayElementAtIndex(features.arraySize - 1).objectReferenceValue = feature;
        map.arraySize++;
        map.GetArrayElementAtIndex(map.arraySize - 1).longValue = localId;
        so.ApplyModifiedPropertiesWithoutUndo();
    }
}
