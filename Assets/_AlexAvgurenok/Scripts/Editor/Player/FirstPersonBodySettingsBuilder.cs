using Avgurenok.Gameplay;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Creates Settings/Player/FirstPersonBodySettings.asset (model = forgotten52_fp.fbx, controller = Forgotten.controller)
/// and adds it to Player Settings -> Preloaded Assets. Idempotent; existing tuned values are kept.
/// Web Build Profiles keep their own preloadedAssets list: the builder adds the asset there too.
/// </summary>
public static class FirstPersonBodySettingsBuilder
{
    private const string AssetPath = "Assets/_AlexAvgurenok/Settings/Player/FirstPersonBodySettings.asset";
    private const string ModelPath = "Assets/_AlexAvgurenok/Models/PLAYER_(forgotten)/forgotten52_fp.fbx";
    private const string ControllerPath = "Assets/_AlexAvgurenok/Animations&Controllers/forgotten/Forgotten.controller";

    [MenuItem("IRON MAW/Player/Build First Person Body Settings")]
    private static void Menu() => Debug.Log(Build());

    public static string Build()
    {
        var settings = AssetDatabase.LoadAssetAtPath<FirstPersonBodySettings>(AssetPath);
        bool created = settings == null;
        if (created)
        {
            settings = ScriptableObject.CreateInstance<FirstPersonBodySettings>();
            AssetDatabase.CreateAsset(settings, AssetPath);
        }

        var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
        var controller = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(ControllerPath);
        if (model == null || controller == null) return $"FirstPersonBodySettings: missing model ({ModelPath}) or controller ({ControllerPath}).";

        var so = new SerializedObject(settings);
        so.FindProperty("_model").objectReferenceValue = model;
        so.FindProperty("_controller").objectReferenceValue = controller;
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(settings);

        // PlayerSettings.Get/SetPreloadedAssets did not persist here: go through the serialized list.
        Object projectSettings = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset")[0];
        var pso = new SerializedObject(projectSettings);
        SerializedProperty list = pso.FindProperty("preloadedAssets");
        bool present = false;
        for (int i = 0; i < list.arraySize; i++)
            if (list.GetArrayElementAtIndex(i).objectReferenceValue == settings) present = true;
        if (!present)
        {
            list.arraySize++;
            list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = settings;
            pso.ApplyModifiedPropertiesWithoutUndo();
        }

        int profilesAdded = AddToWebProfiles(settings);

        AssetDatabase.SaveAssets();
        AssetDatabase.ImportAsset(AssetPath, ImportAssetOptions.ForceUpdate);
        return $"FirstPersonBodySettings {(created ? "created" : "updated")}, {(present ? "already preloaded" : "added to Preloaded Assets")}, " +
               $"{profilesAdded} Web Build Profile(s) extended: {AssetPath}";
    }

    /// <summary>
    /// Build Profiles keep their own PlayerSettings copy (BuildProfilePlayerSettings sub-asset) with its own preloadedAssets:
    /// the settings asset must be listed there too or the Web player has none (the owner's body then fails to spawn).
    /// </summary>
    private static int AddToWebProfiles(Object settings)
    {
        int added = 0;
        foreach (string path in AssetDatabase.FindAssets("t:BuildProfile", new[] { "Assets/Settings/Build Profiles" }))
        {
            string assetPath = AssetDatabase.GUIDToAssetPath(path);
            if (!System.IO.Path.GetFileName(assetPath).StartsWith("Web")) continue;
            foreach (Object sub in AssetDatabase.LoadAllAssetsAtPath(assetPath))
            {
                if (sub == null || sub.GetType().Name != "BuildProfilePlayerSettings") continue;
                var so = new SerializedObject(sub);
                SerializedProperty list = so.FindProperty("preloadedAssets");
                if (list == null) { Debug.LogError($"FirstPersonBodySettingsBuilder: no preloadedAssets in the player settings of {assetPath}."); continue; }
                bool has = false;
                for (int i = 0; i < list.arraySize; i++)
                    if (list.GetArrayElementAtIndex(i).objectReferenceValue == settings) has = true;
                if (has) continue;
                list.arraySize++;
                list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = settings;
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(sub);
                added++;
            }
        }
        return added;
    }
}
