using Avgurenok.API;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEngine;

/// <summary>Puts IntroManualIssuer on the Player prefab root and wires the sheet prefab and dev settings.</summary>
public static class IntroManualSetup
{
    private const string PlayerPath = "Assets/_AlexAvgurenok/Prefabs/Player.prefab";
    private const string DevLaunchPath = "Assets/_AlexAvgurenok/Settings/Dev/DevLaunchSettings.asset";
    private const string PaperFontPath = "Assets/_AlexAvgurenok/Settings/UI/PaperFont.asset";

    [MenuItem("IRON MAW/Paper/Add Intro Manual To Player")]
    public static void Setup()
    {
        GameObject root = PrefabUtility.LoadPrefabContents(PlayerPath);
        try
        {
            var issuer = root.GetComponent<IntroManualIssuer>() ?? root.AddComponent<IntroManualIssuer>();
            var so = new SerializedObject(issuer);
            so.FindProperty("_sheetPrefab").objectReferenceValue =
                AssetDatabase.LoadAssetAtPath<GameObject>(PaperAssetsBuilder.SheetPrefabPath).GetComponent<PaperSheet>();
            so.FindProperty("_devLaunchSettings").objectReferenceValue = AssetDatabase.LoadAssetAtPath<DevLaunchSettingsSO>(DevLaunchPath);
            so.ApplyModifiedPropertiesWithoutUndo();

            // The same pixel font draws the short machine notices under the crosshair (ContributorNotice).
            PlayerInteractor interactor = root.GetComponentInChildren<PlayerInteractor>(true);
            if (interactor == null) Debug.LogError("[IntroManualSetup] No PlayerInteractor on the Player prefab: notices stay off.");
            else
            {
                var interactorSo = new SerializedObject(interactor);
                interactorSo.FindProperty("_noticeFont").objectReferenceValue = AssetDatabase.LoadAssetAtPath<PaperFontSO>(PaperFontPath);
                interactorSo.ApplyModifiedPropertiesWithoutUndo();
            }

            PrefabUtility.SaveAsPrefabAsset(root, PlayerPath);
            Debug.Log("[IntroManualSetup] IntroManualIssuer is on the Player prefab.");
        }
        finally { PrefabUtility.UnloadPrefabContents(root); }
    }
}
