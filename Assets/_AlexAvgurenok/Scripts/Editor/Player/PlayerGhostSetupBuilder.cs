using System.Linq;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Sets up the ghost state in one click. Idempotent.
///   1. Layer "PlayerGhost": collides like DefaultPlayer with the world, but not with players (DefaultPlayer and the
///      local one's BlockCamera), ghosts, items or creatures,
///      so the living never bump into an invisible body and a ghost walks through loose items.
///   2. Player.prefab: PlayerGhost and PlayerSpectateView on the [Status] object (next to PlayerHealth), its paper font from PlayerInteractor,
///      the container reference, and the ghost materials on PlayerBodyDamageView.
///   3. Layer "GhostBody" for shown ghost bodies: in the player cameras' culling mask, out of Web_Renderer's prepass/opaque/
///      transparent masks, drawn after post-processing by GhostBodyRendererFeature (added to Web_Renderer). PC_Renderer is
///      a parked copy and stays untouched.
/// </summary>
public static class PlayerGhostSetupBuilder
{
    private const string PlayerPath = "Assets/_AlexAvgurenok/Prefabs/Player.prefab";
    private const string GhostBodyPath = "Assets/_AlexAvgurenok/Materials&Textures/PLAYER_(forgotten)/M_Forgotten_Body_5_GHOST.mat";
    private const string GhostHairPath = "Assets/_AlexAvgurenok/Materials&Textures/PLAYER_(forgotten)/M_Forgotten_Hair_Ghost.mat";
    private const string GhostLayer = "PlayerGhost";
    private const string GhostBodyLayer = "GhostBody";
    private const string WebRendererPath = "Assets/_AlexAvgurenok/Settings/URP/Web_Renderer.asset";
    private const string LivingLayer = "DefaultPlayer";

    private static readonly string[] PassThroughLayers =
    {
        // BlockCamera: the local living player's root sits there (BlockCamera.cs), remote players on DefaultPlayer.
        "DefaultPlayer", "BlockCamera", GhostLayer, "WorldItem", "DroppedItem_SelfIgnore", "Creature", "HeldItem_Overlay", "HeldItem_Normal",
    };

    [MenuItem("IRON MAW/Player/Setup Ghost")]
    private static void Menu() => Debug.Log(Build());

    public static string Build()
    {
        var log = new System.Text.StringBuilder();
        int layer = EnsureLayer(GhostLayer, log);
        int bodyLayer = EnsureLayer(GhostBodyLayer, log);
        if (layer < 0 || bodyLayer < 0) return log.ToString();
        SetupCollisions(layer, log);
        WirePlayer(bodyLayer, log);
        SetupRenderer(bodyLayer, log);
        AssetDatabase.SaveAssets();
        return log.ToString();
    }

    internal static int EnsureLayer(string layerName, System.Text.StringBuilder log)
    {
        int existing = LayerMask.NameToLayer(layerName);
        if (existing >= 0) return existing;

        var tagManager = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);
        SerializedProperty layers = tagManager.FindProperty("layers");
        for (int i = 8; i < layers.arraySize; i++)
        {
            SerializedProperty slot = layers.GetArrayElementAtIndex(i);
            if (!string.IsNullOrEmpty(slot.stringValue)) continue;
            slot.stringValue = layerName;
            tagManager.ApplyModifiedPropertiesWithoutUndo();
            log.Append($"layer {layerName} = {i}; ");
            return i;
        }
        log.Append($"⚠️ no free layer slot for {layerName}; ");
        return -1;
    }

    private static void SetupRenderer(int bodyLayer, System.Text.StringBuilder log)
    {
        var data = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(WebRendererPath);
        if (data == null)
        {
            log.Append("⚠️ Web_Renderer not found; ");
            return;
        }

        int bit = 1 << bodyLayer;
        data.prepassLayerMask &= ~bit;
        data.opaqueLayerMask &= ~bit;
        data.transparentLayerMask &= ~bit;

        var feature = data.rendererFeatures.OfType<GhostBodyRendererFeature>().FirstOrDefault();
        if (feature == null)
        {
            feature = ScriptableObject.CreateInstance<GhostBodyRendererFeature>();
            feature.name = "Ghost Bodies";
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
            log.Append("GhostBodyRendererFeature added to Web_Renderer; ");
        }

        var featureSo = new SerializedObject(feature);
        featureSo.FindProperty("_layerMask").intValue = bit;
        featureSo.ApplyModifiedPropertiesWithoutUndo();
        data.SetDirty();
        EditorUtility.SetDirty(data);
        log.Append($"Web_Renderer masks exclude {GhostBodyLayer}; ");
    }

    private static void SetupCollisions(int ghost, System.Text.StringBuilder log)
    {
        int living = LayerMask.NameToLayer(LivingLayer);
        for (int other = 0; other < 32; other++)
        {
            bool collides = living < 0 || !Physics.GetIgnoreLayerCollision(living, other);
            Physics.IgnoreLayerCollision(ghost, other, !collides);
        }
        foreach (string name in PassThroughLayers)
        {
            int other = LayerMask.NameToLayer(name);
            if (other >= 0) Physics.IgnoreLayerCollision(ghost, other, true);
        }
        log.Append("ghost collision row set; ");
    }

    private static void WirePlayer(int bodyLayer, System.Text.StringBuilder log)
    {
        var bodyMaterial = AssetDatabase.LoadAssetAtPath<Material>(GhostBodyPath);
        var hairMaterial = AssetDatabase.LoadAssetAtPath<Material>(GhostHairPath);
        if (bodyMaterial == null || hairMaterial == null) log.Append("⚠️ ghost materials not found; ");

        GameObject root = PrefabUtility.LoadPrefabContents(PlayerPath);
        try
        {
            var container = root.GetComponent<PlayerComponentsContainer>();
            GameObject status = root.GetComponentInChildren<PlayerHealth>(true).gameObject;
            if (!status.TryGetComponent(out PlayerGhost ghost)) ghost = status.AddComponent<PlayerGhost>();

            var ghostSo = new SerializedObject(ghost);
            PlayerInteractor interactor = root.GetComponentInChildren<PlayerInteractor>(true);
            if (interactor != null)
                ghostSo.FindProperty("_font").objectReferenceValue = new SerializedObject(interactor).FindProperty("_noticeFont").objectReferenceValue;
            ghostSo.ApplyModifiedPropertiesWithoutUndo();

            if (!status.TryGetComponent(out PlayerSpectateView spectate)) spectate = status.AddComponent<PlayerSpectateView>();

            var containerSo = new SerializedObject(container);
            containerSo.FindProperty("_ghost").objectReferenceValue = ghost;
            containerSo.FindProperty("_spectateView").objectReferenceValue = spectate;
            containerSo.ApplyModifiedPropertiesWithoutUndo();

            PlayerBodyDamageView view = root.GetComponentInChildren<PlayerBodyDamageView>(true);
            if (view != null)
            {
                var viewSo = new SerializedObject(view);
                viewSo.FindProperty("_ghost").objectReferenceValue = ghost;
                viewSo.FindProperty("_ghostBodyMaterial").objectReferenceValue = bodyMaterial;
                viewSo.FindProperty("_ghostHairMaterial").objectReferenceValue = hairMaterial;
                viewSo.ApplyModifiedPropertiesWithoutUndo();
            }
            else log.Append("⚠️ no PlayerBodyDamageView: run IRON MAW/Player/Setup Death And Corpse first; ");

            // Every camera that already sees the players' own layers (the eye, its death-view clone source).
            int cameras = 0;
            foreach (Camera camera in root.GetComponentsInChildren<Camera>(true))
            {
                if ((camera.cullingMask & 1) == 0) continue;
                camera.cullingMask |= 1 << bodyLayer;
                cameras++;
            }

            PrefabUtility.SaveAsPrefabAsset(root, PlayerPath);
            log.Append($"Player wired (PlayerGhost, container, body view ghost look, {cameras} camera(s) see {GhostBodyLayer}); ");
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }
}
