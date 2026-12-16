using System.Linq;
using System.Text;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Sets up the in-game HUD canvas (HudCanvas) in one click. Idempotent.
///   1. Layer "HUD": in the player cameras' culling mask, out of Web_Renderer's prepass/opaque/transparent masks.
///   2. HudRendererFeature on Web_Renderer, drawing exactly that layer after post-processing (AfterPostOrder).
///   3. Player.prefab: the old Screen Space - Overlay death-fade canvas is removed (VoidExposureState builds the fade
///      on the HUD canvas now). PC_Renderer is a parked copy and stays untouched.
/// </summary>
public static class PlayerHudSetupBuilder
{
    private const string PlayerPath = "Assets/_AlexAvgurenok/Prefabs/Player.prefab";
    private const string WebRendererPath = "Assets/_AlexAvgurenok/Settings/URP/Web_Renderer.asset";

    [MenuItem("IRON MAW/Player/Setup HUD")]
    private static void Menu() => Debug.Log(Build());

    public static string Build()
    {
        var log = new StringBuilder();
        int layer = PlayerGhostSetupBuilder.EnsureLayer(HudCanvas.LayerName, log);
        if (layer < 0) return log.ToString();
        SetupRenderer(layer, log);
        WirePlayer(layer, log);
        AssetDatabase.SaveAssets();
        return log.ToString();
    }

    private static void SetupRenderer(int layer, StringBuilder log)
    {
        var data = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(WebRendererPath);
        if (data == null)
        {
            log.Append("⚠️ Web_Renderer not found; ");
            return;
        }

        int bit = 1 << layer;
        data.prepassLayerMask &= ~bit;
        data.opaqueLayerMask &= ~bit;
        data.transparentLayerMask &= ~bit;

        var feature = data.rendererFeatures.OfType<HudRendererFeature>().FirstOrDefault();
        if (feature == null)
        {
            feature = ScriptableObject.CreateInstance<HudRendererFeature>();
            feature.name = "HUD";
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
            log.Append("HudRendererFeature added to Web_Renderer; ");
        }

        var featureSo = new SerializedObject(feature);
        featureSo.FindProperty("_layerMask").intValue = bit;
        featureSo.ApplyModifiedPropertiesWithoutUndo();
        data.SetDirty();
        EditorUtility.SetDirty(data);
        log.Append($"Web_Renderer masks exclude {HudCanvas.LayerName}; ");
    }

    private static void WirePlayer(int layer, StringBuilder log)
    {
        GameObject root = PrefabUtility.LoadPrefabContents(PlayerPath);
        try
        {
            // Every camera that already sees the players' own layers (the eye, its death-view clone source).
            int cameras = 0;
            foreach (Camera camera in root.GetComponentsInChildren<Camera>(true))
            {
                if ((camera.cullingMask & 1) == 0) continue;
                camera.cullingMask |= 1 << layer;
                cameras++;
            }

            int removed = 0;
            foreach (Canvas canvas in root.GetComponentsInChildren<Canvas>(true))
            {
                if (canvas == null || canvas.renderMode != RenderMode.ScreenSpaceOverlay) continue;
                Transform parent = canvas.transform.parent;
                if (parent != null && parent.GetComponentInParent<Canvas>(true) != null) continue; // nested: goes with its root
                Object.DestroyImmediate(canvas.gameObject);
                removed++;
            }

            PrefabUtility.SaveAsPrefabAsset(root, PlayerPath);
            log.Append($"Player: {cameras} camera(s) see {HudCanvas.LayerName}, {removed} overlay canvas(es) removed; ");
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }
}
