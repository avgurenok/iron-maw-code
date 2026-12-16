using System;
using System.Collections.Generic;
using System.Linq;
using Avgurenok.API;
using Avgurenok.Gameplay;
using Unity.Netcode;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// RunSystems.prefab: the per-run network systems that used to sit on the locomotive root, grouped by area:
/// Route (stations, schedule, crew losses, leg loot, rescue crate, sun gate, snow prints), Economy (wallet, altar, rates, shop,
/// death debt), Monsters (owl, meat dogs), Telemetry (leg analytics, player stats). The area builders
/// (Economy, Shop, Owl, Meat Dogs, Leg Rules, Persecutor) write into these children. Idempotent.
/// </summary>
[NoAutoStaticsCleanup]
public static class RunSystemsBuilder
{
    public const string PrefabPath = "Assets/_AlexAvgurenok/Prefabs/RunSystems.prefab";
    private const string LocomotivePath = "Assets/_AlexAvgurenok/Prefabs/Locomotive.prefab";
    private const string NetworkPrefabsPath = "Assets/DefaultNetworkPrefabs.asset";
    private const string DevLaunchSettingsPath = "Assets/_AlexAvgurenok/Settings/Dev/DevLaunchSettings.asset";
    private const string GroundSurfacesPath = "Assets/_AlexAvgurenok/Settings/Rendering/GroundSurfaceMaterials.asset";
    private const string FootprintDir = "Assets/_AlexAvgurenok/Materials&Textures/Footprint/";
    private const string SnowPrintMaterialPath = FootprintDir + "M_SnowPrint.mat";
    private const string SnowPrintTexturePath = FootprintDir + "FootPrint_Snow.png";

    public const string Route = "Route";
    public const string Economy = "Economy";
    public const string Monsters = "Monsters";
    public const string Telemetry = "Telemetry";

    // Where each system lives. Order = add order; removal from the locomotive runs in reverse (RequireComponent).
    private static readonly (Type Type, string Area)[] Layout =
    {
        (typeof(TrainArrivalTimer), Route),
        (typeof(StationDirector), Route),
        (typeof(CrewLossLedger), Route),
        (typeof(StationSunGate), Route),
        (typeof(RescueCoalDrop), Route),
        (typeof(LegLootSpawner), Route),
        (typeof(StationHiddenLoot), Route),
        (typeof(MoneyWallet), Economy),
        (typeof(RemnantPayoutRate), Economy),
        (typeof(AltarIntake), Economy),
        (typeof(RemnantRateDirector), Economy),
        (typeof(DeathDebtDirector), Economy),
        (typeof(StationShop), Economy),
        (typeof(OwlDirector), Monsters),
        (typeof(MeatDogDirector), Monsters),
        (typeof(LegTelemetry), Telemetry),
        (typeof(PlayerRunStatsRecorder), Telemetry),
    };

    [MenuItem("IRON MAW/Run/Rebuild Run Systems")]
    public static void Build()
    {
        EnsurePrefab();
        Edit(root =>
        {
            var devLaunch = AssetDatabase.LoadAssetAtPath<DevLaunchSettingsSO>(DevLaunchSettingsPath);
            if (devLaunch == null) Debug.LogWarning($"[{nameof(RunSystemsBuilder)}] No DevLaunchSettings at {DevLaunchSettingsPath}.");

            GameObject route = Area(root, Route);
            GetOrAdd<TrainArrivalTimer>(route);
            GetOrAdd<StationDirector>(route).EditorSetup(devLaunch, LocomotiveRigBuilder.NoseZ, LocomotiveRigBuilder.TailZ);
            GetOrAdd<CrewLossLedger>(route);
            GetOrAdd<WorldOrigin>(route); // floating origin: rebase at docking
            GetOrAdd<SnowPrints>(route).EditorSetup(EnsureSnowPrintMaterial(),
                AssetDatabase.LoadAssetAtPath<GroundSurfaceMaterialsSO>(GroundSurfacesPath));

            EconomySetupBuilder.SetupRunSystems(Area(root, Economy));
            GetOrAdd<MeatDogDirector>(Area(root, Monsters)); // prefab refs: IRON MAW/Creatures/Setup Meat Dogs
            GetOrAdd<OwlDirector>(Area(root, Monsters)); // prefab ref: IRON MAW/Monsters/Setup Owl
            Area(root, Telemetry);
            StripNestedNetworkObjects(root);
        });
        RegisterNetworkPrefab();
        AssetDatabase.SaveAssets();
        Debug.Log($"[{nameof(RunSystemsBuilder)}] Rebuilt {PrefabPath}. Leg systems: IRON MAW/Route/Setup Leg Rules.");
    }

    /// <summary>
    /// One-time move of the run systems off Locomotive.prefab with their tuned values; also moves
    /// StationDistancePanel from the locomotive root onto the cab object that holds its lamps.
    /// Safe to rerun: does nothing once the locomotive is clean.
    /// </summary>
    [MenuItem("IRON MAW/Run/Migrate Run Systems From Locomotive")]
    public static void MigrateFromLocomotive()
    {
        EnsurePrefab();
        GameObject loco = PrefabUtility.LoadPrefabContents(LocomotivePath);
        GameObject run = PrefabUtility.LoadPrefabContents(PrefabPath);
        try
        {
            int moved = 0;
            foreach ((Type type, string area) in Layout)
            {
                Component src = loco.GetComponent(type);
                if (src == null) continue;
                Component dst = Area(run, area).GetComponent(type);
                if (dst == null) dst = Area(run, area).AddComponent(type);
                EditorUtility.CopySerialized(src, dst);
                WarnLocomotiveRefs(dst, loco);
                moved++;
            }
            foreach ((Type type, string _) in Layout.Reverse())
                foreach (Component c in loco.GetComponents(type)) Object.DestroyImmediate(c);

            MoveDistancePanel(loco);

            PrefabUtility.SaveAsPrefabAsset(run, PrefabPath);
            PrefabUtility.SaveAsPrefabAsset(loco, LocomotivePath);
            Debug.Log($"[{nameof(RunSystemsBuilder)}] Moved {moved} run systems from {LocomotivePath} to {PrefabPath}.");
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(run);
            PrefabUtility.UnloadPrefabContents(loco);
        }
        RegisterNetworkPrefab();
        AssetDatabase.SaveAssets();
    }

    /// <summary>Loads RunSystems.prefab, runs <paramref name="edit"/> on its root and saves it.</summary>
    public static void Edit(Action<GameObject> edit)
    {
        EnsurePrefab();
        GameObject root = PrefabUtility.LoadPrefabContents(PrefabPath);
        try
        {
            edit(root);
            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    /// <summary>
    /// Footprint material for SnowPrints: PSX Lit with exactly the keyword set of the cowcatcher IM_Decal (Alpha Clip, Vertex
    /// lighting, Decal, Vertex Color), so it ships no new Web variant. Created once; keywords and the decal settings are
    /// re-applied every run, the tint (Base Color) is left to tuning.
    /// </summary>
    private static Material EnsureSnowPrintMaterial()
    {
        var material = AssetDatabase.LoadAssetAtPath<Material>(SnowPrintMaterialPath);
        if (material == null)
        {
            Shader shader = Shader.Find("IRON MAW/PSX Lit");
            if (shader == null) throw new InvalidOperationException("Shader 'IRON MAW/PSX Lit' not found.");
            material = new Material(shader) { name = "M_SnowPrint" };
            material.SetColor("_BaseColor", new Color(0.62f, 0.68f, 0.80f, 1f)); // shadowed snow
            AssetDatabase.CreateAsset(material, SnowPrintMaterialPath);
        }

        material.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(SnowPrintTexturePath));
        material.SetFloat("_PSXLighting", 0f);
        material.SetFloat("_AlphaClip", 1f);
        material.SetFloat("_Cutoff", 0.5f);
        material.SetFloat("_DecalMode", 1f);
        material.SetFloat("_UseVertexColor", 1f);
        material.SetFloat("_VertexColorStrength", 1f);
        material.SetFloat("_VertexColorAlphaAO", 0f);
        material.SetFloat("_DecalVertexAlphaFade", 1f);
        material.SetFloat("_DepthOffsetFactor", -2f);
        material.SetFloat("_DepthOffsetUnits", -2f);
        material.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Back);
        material.enableInstancing = false;
        string[] keywords = { "_ALPHATEST_ON", "_PSXLIGHTING_VERTEX", "_PSX_DECAL", "_VERTEXCOLOR_ON" };
        foreach (string keyword in material.shaderKeywords)
            if (!keywords.Contains(keyword)) material.DisableKeyword(keyword);
        foreach (string keyword in keywords) material.EnableKeyword(keyword);
        EditorUtility.SetDirty(material);
        return material;
    }

    /// <summary>The area child (Route, Economy, ...) of a RunSystems root, created if missing.</summary>
    public static GameObject Area(GameObject root, string area)
    {
        Transform t = root.transform.Find(area);
        if (t != null) return t.gameObject;
        var go = new GameObject(area);
        go.transform.SetParent(root.transform, false);
        return go;
    }

    /// <summary>Read-only access to an area of the saved prefab (balance tools).</summary>
    public static T Find<T>() where T : Component
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        return prefab != null ? prefab.GetComponentInChildren<T>(true) : null;
    }

    private static void EnsurePrefab()
    {
        if (AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath) != null) return;
        var root = new GameObject("RunSystems");
        try
        {
            root.AddComponent<NetworkObject>();
            root.AddComponent<RunSystems>();
            foreach (string area in new[] { Route, Economy, Monsters, Telemetry }) Area(root, area);
            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }

    // One NetworkObject on the root; a nested one (e.g. pulled in by a RequireComponent) breaks spawning.
    private static void StripNestedNetworkObjects(GameObject root)
    {
        foreach (NetworkObject n in root.GetComponentsInChildren<NetworkObject>(true))
            if (n.gameObject != root)
            {
                Debug.LogWarning($"[{nameof(RunSystemsBuilder)}] Removed a nested NetworkObject from {n.name}.");
                Object.DestroyImmediate(n);
            }
    }

    private static void MoveDistancePanel(GameObject loco)
    {
        if (!loco.TryGetComponent(out StationDistancePanel src)) return;
        Transform host = LocomotiveRigBuilder.DistancePanelHost(loco);
        if (host == null)
        {
            Debug.LogError($"[{nameof(RunSystemsBuilder)}] No distance panel host on the locomotive; StationDistancePanel stays on the root.");
            return;
        }
        StationDistancePanel dst = GetOrAdd<StationDistancePanel>(host.gameObject);
        EditorUtility.CopySerialized(src, dst);
        Object.DestroyImmediate(src);
    }

    // A moved component must not point into the locomotive: that reference dies on save.
    private static void WarnLocomotiveRefs(Component moved, GameObject loco)
    {
        var so = new SerializedObject(moved);
        SerializedProperty p = so.GetIterator();
        var locoObjects = new HashSet<Object>(loco.GetComponentsInChildren<Component>(true).Cast<Object>()
            .Concat(loco.GetComponentsInChildren<Transform>(true).Select(t => (Object)t.gameObject)));
        while (p.Next(true))
            if (p.propertyType == SerializedPropertyType.ObjectReference && p.objectReferenceValue != null && locoObjects.Contains(p.objectReferenceValue))
                Debug.LogError($"[{nameof(RunSystemsBuilder)}] {moved.GetType().Name}.{p.propertyPath} pointed into the locomotive ({p.objectReferenceValue.name}); it is lost. Resolve it at runtime via RunSystems.");
    }

    private static void RegisterNetworkPrefab()
    {
        var list = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(NetworkPrefabsPath);
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        if (list == null || prefab == null)
        {
            Debug.LogError($"[{nameof(RunSystemsBuilder)}] Cannot register {PrefabPath} in {NetworkPrefabsPath}.");
            return;
        }
        if (list.PrefabList.Any(p => p.Prefab == prefab)) return;
        list.Add(new NetworkPrefab { Prefab = prefab });
        EditorUtility.SetDirty(list);
    }

    private static T GetOrAdd<T>(GameObject go) where T : Component
        => go.TryGetComponent(out T existing) ? existing : go.AddComponent<T>();
}
