using System;
using System.Linq;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEngine;

/// <summary>
/// IRON MAW/Economy/Setup Economy (idempotent): EconomySettings asset, the ground-hole mask material, "Ground Holes = Cut"
/// on the land/bank/ice materials, MoneyWallet + AltarIntake on RunSystems/Economy, AltarWell + AltarMoneyDisplay
/// on Hall_PlatformAltar. LocomotiveRigBuilder and StationKitBuilder call the per-prefab parts, so their rebuilds keep it.
/// Remnant values are per-prefab tuning and are never touched here.
/// </summary>
public static class EconomySetupBuilder
{
    public const string SettingsPath = "Assets/_AlexAvgurenok/Settings/Economy/EconomySettings.asset";
    private const string RequisitionSettingsPath = "Assets/_AlexAvgurenok/Settings/Route/RequisitionSettings.asset";
    private const string RemnantFolder = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Remnants";
    private const string HoleMaskMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/_station/M_GroundHoleMask.mat";
    private const string HoleMaskShaderName = "Hidden/IRON MAW/Ground Hole Mask";
    private const string AltarModulePath = "Assets/_AlexAvgurenok/Procedural/Stations/Modules/Hall_PlatformAltar.prefab";
    private const string GroundHoleProperty = "_GroundHoleComp";
    private const string CrtMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/_station/M_AltarCRT.mat";
    private const string CrtShaderName = "IRON MAW/CRT Screen";
    private const string PaperFontPath = "Assets/_AlexAvgurenok/Settings/UI/PaperFont.asset";
    private const float GroundHoleCut = 3f; // CompareFunction.Equal

    private static readonly string[] CutMaterialPaths =
    {
        "Assets/_AlexAvgurenok/Procedural/Railroad/M_RailGround.mat",
        "Assets/_AlexAvgurenok/Procedural/Railroad/M_CoastBank.mat",
        "Assets/_AlexAvgurenok/Materials&Textures/Ice/M_Ice.mat",
    };

    [MenuItem("IRON MAW/Economy/Setup Economy")]
    public static void Setup()
    {
        EnsureSettings();
        EnsureHoleMaskMaterial();
        CutGroundMaterials();
        RunSystemsBuilder.Edit(root => SetupRunSystems(RunSystemsBuilder.Area(root, RunSystemsBuilder.Economy)));
        EditPrefab(AltarModulePath, SetupAltar);
        AssetDatabase.SaveAssets();
        Debug.Log($"[{nameof(EconomySetupBuilder)}] Economy set up.");
    }

    /// <summary>RunSystems/Economy: the crew wallet, the server half of the altar wells, rates, death debt and the shop.</summary>
    public static void SetupRunSystems(GameObject root)
    {
        MoneyWallet wallet = GetOrAdd<MoneyWallet>(root);
        var so = new SerializedObject(wallet);
        so.FindProperty("_settings").objectReferenceValue = EnsureSettings();
        so.ApplyModifiedPropertiesWithoutUndo();
        GetOrAdd<RemnantPayoutRate>(root);
        GetOrAdd<AltarIntake>(root);
        GetOrAdd<RemnantRateDirector>(root);
        GetOrAdd<DeathDebtDirector>(root);
        RequisitionDirector requisitions = GetOrAdd<RequisitionDirector>(root);
        var reqSo = new SerializedObject(requisitions);
        reqSo.FindProperty("_settings").objectReferenceValue = EnsureRequisitionSettings();
        reqSo.ApplyModifiedPropertiesWithoutUndo();
        StationShopSetupBuilder.SetupRunSystems(root);
    }

    /// <summary>Hall_PlatformAltar instance: the well at its Well socket and the drum display. No-op for other modules.</summary>
    public static void SetupAltar(GameObject instance)
    {
        if (!instance.TryGetComponent(out StationAltarCounter _)) return;

        Transform mouth = instance.GetComponentsInChildren<Transform>(true)
            .FirstOrDefault(t => t.name.EndsWith("_Well1_Socket", StringComparison.Ordinal));
        if (mouth == null)
        {
            Debug.LogError($"[{nameof(EconomySetupBuilder)}] {instance.name}: no *_Well1_Socket, the altar well is not set up.");
            return;
        }

        AltarWell well = GetOrAdd<AltarWell>(instance);
        var so = new SerializedObject(well);
        so.FindProperty("_mouth").objectReferenceValue = mouth;
        so.FindProperty("_holeMaskMaterial").objectReferenceValue = EnsureHoleMaskMaterial();
        so.ApplyModifiedPropertiesWithoutUndo();
        GetOrAdd<AltarMoneyDisplay>(instance);

        Transform screen = instance.GetComponentsInChildren<Transform>(true)
            .FirstOrDefault(t => t.name.EndsWith("_Screen_Pivot", StringComparison.Ordinal));
        if (screen == null)
        {
            Debug.LogError($"[{nameof(EconomySetupBuilder)}] {instance.name}: no *_Screen_Pivot, the rate screen is not set up.");
            return;
        }
        AltarRateScreen rateScreen = GetOrAdd<AltarRateScreen>(instance);
        var screenSo = new SerializedObject(rateScreen);
        screenSo.FindProperty("_screenPivot").objectReferenceValue = screen;
        screenSo.FindProperty("_font").objectReferenceValue = AssetDatabase.LoadAssetAtPath<PaperFontSO>(PaperFontPath);
        screenSo.FindProperty("_material").objectReferenceValue = EnsureMaterial(CrtMaterialPath, CrtShaderName, "M_AltarCRT");
        screenSo.ApplyModifiedPropertiesWithoutUndo();
    }

    // Sheet names of the requisitionable Remnants (prefab name -> English label, translated in ru.txt).
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    private static readonly (string Prefab, string Label, float Weight)[] RequisitionRemnants =
    {
        ("Towel", "TOWEL", 1f), ("Boot", "BOOT", 1f), ("PaintCan", "PAINT CAN", 1f), ("Cement", "CEMENT SACK", 1f),
        ("Barrel", "BARREL", 1f), ("BrokenWheel", "BROKEN WHEEL", 1f), ("WoodBoxBig", "WOODEN CRATE", 0.5f),
    };

    /// <summary>Creates the requisition settings once; fills the Remnant list only while it is empty (tuning is kept).</summary>
    private static RequisitionSettingsSO EnsureRequisitionSettings()
    {
        var settings = AssetDatabase.LoadAssetAtPath<RequisitionSettingsSO>(RequisitionSettingsPath);
        if (settings == null)
        {
            settings = ScriptableObject.CreateInstance<RequisitionSettingsSO>();
            AssetDatabase.CreateAsset(settings, RequisitionSettingsPath);
        }
        if (settings.Remnants.Length > 0) return settings;
        var entries = new System.Collections.Generic.List<RequisitionSettingsSO.RemnantEntry>();
        foreach (var (prefab, label, weight) in RequisitionRemnants)
        {
            var remnant = AssetDatabase.LoadAssetAtPath<Remnant>($"{RemnantFolder}/{prefab}.prefab");
            if (remnant == null)
            {
                Debug.LogError($"[{nameof(EconomySetupBuilder)}] Requisition Remnant {RemnantFolder}/{prefab}.prefab not found.");
                continue;
            }
            entries.Add(new RequisitionSettingsSO.RemnantEntry { Prefab = remnant, Label = label, Weight = weight });
        }
        settings.EditorSetRemnants(entries.ToArray());
        EditorUtility.SetDirty(settings);
        return settings;
    }

    private static EconomySettingsSO EnsureSettings()
    {
        var settings = AssetDatabase.LoadAssetAtPath<EconomySettingsSO>(SettingsPath);
        if (settings != null) return settings;

        settings = ScriptableObject.CreateInstance<EconomySettingsSO>();
        AssetDatabase.CreateAsset(settings, SettingsPath);
        return settings;
    }

    private static Material EnsureHoleMaskMaterial() => EnsureMaterial(HoleMaskMaterialPath, HoleMaskShaderName, "M_GroundHoleMask");

    private static Material EnsureMaterial(string path, string shaderName, string name)
    {
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material != null) return material;

        Shader shader = Shader.Find(shaderName);
        if (shader == null) throw new InvalidOperationException($"Shader '{shaderName}' not found.");
        material = new Material(shader) { name = name };
        AssetDatabase.CreateAsset(material, path);
        return material;
    }

    private static void CutGroundMaterials()
    {
        foreach (string path in CutMaterialPaths)
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null || !material.HasProperty(GroundHoleProperty))
            {
                Debug.LogError($"[{nameof(EconomySetupBuilder)}] {path}: missing or not PSX Lit, the well hole won't cut it.");
                continue;
            }
            if (Mathf.Approximately(material.GetFloat(GroundHoleProperty), GroundHoleCut)) continue;
            material.SetFloat(GroundHoleProperty, GroundHoleCut);
            EditorUtility.SetDirty(material);
        }
    }

    private static void EditPrefab(string path, Action<GameObject> edit)
    {
        GameObject root = PrefabUtility.LoadPrefabContents(path);
        try
        {
            edit(root);
            PrefabUtility.SaveAsPrefabAsset(root, path);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    private static T GetOrAdd<T>(GameObject go) where T : Component
        => go.TryGetComponent(out T existing) ? existing : go.AddComponent<T>();
}
