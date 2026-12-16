using System;
using System.Collections.Generic;
using System.Linq;
using Avgurenok.Gameplay;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// IRON MAW/Economy/Setup Station Shop (idempotent): the StationShopSettings asset (created with the default catalog only
/// when missing; prices are tuning and are never overwritten), the crew's starting balance = StartingFlashlights x the
/// flashlight price, hat shop texts and perks (only where still unset), StationShop on RunSystems/Economy, then the
/// Shop_* kit modules are rebuilt. StationKitBuilder calls SetupShopProp for every module and EconomySetupBuilder calls
/// SetupLocomotive, so their rebuilds keep the shop.
/// </summary>
[NoAutoStaticsCleanup]
public static class StationShopSetupBuilder
{
    public const string SettingsPath = "Assets/_AlexAvgurenok/Settings/Economy/StationShopSettings.asset";
    private const string ItemFolder = "Assets/_AlexAvgurenok/Prefabs/HeldItems";
    private const string SignModelPath = "Assets/_AlexAvgurenok/Models/Station/Kit_v2/Shop_PriceSign.fbx";
    private const string SignModule = "Shop_PriceSign";
    private const string VitrineModule = "Shop_Vitrine";
    /// <summary>The vitrine's narrow sibling (loudspeaker); same sign stanchion.</summary>
    private const string PodiumModule = "Shop_Podium";
    /// <summary>Sign set back on the vitrine stanchion (socket +Z = front): the cabinet starts 12 cm in front of the sign origin.</summary>
    private const float VitrineSignSetBack = 0.10f;
    private const string CrtMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/_station/M_AltarCRT.mat";
    private const string PaperFontPath = "Assets/_AlexAvgurenok/Settings/UI/PaperFont.asset";
    private const string ShopModulePrefix = "Shop_";
    /// <summary>The crew can buy exactly this many grapple hooks and flashlights at the first station...</summary>
    private const int StartingHooks = 3;
    private const int StartingFlashlights = 1;
    /// <summary>...with this many money to spare.</summary>
    private const int StartingSpare = 5;
    /// <summary>A grapple hook costs this much more than a flashlight.</summary>
    private const int HookOverFlashlight = 10;
    private const int CigarettesPrice = 110;
    private const string CigarettesDescription = "Three cigarettes. Each one mends the body.";
    /// <summary>First guess: half the harpoon launcher (1800). The user tunes it.</summary>
    private const int CoffinPrice = 900;
    private const string CoffinDescription = "Works only bolted to the Carrier. Returns one departed Contributor to the body per leg.";
    /// <summary>Lies along the vitrine like the launcher, at real size (the 2.07 m coffin fits the 3.6 m cage; user 2026-11-29).</summary>
    private const float CoffinDisplayScale = 1f;
    /// <summary>A third of a coffin (user 2026-11-30): cheap enough to buy several over a run.</summary>
    private const int BeaconPrice = 300;
    /// <summary>Real size, upright: the 2.8 m mast pokes above the 2.5 m cage (user 2026-11-30: fine).</summary>
    private const float BeaconDisplayScale = 1f;
    private const string BeaconDescription = "A tungsten lamp on a steel mast. Burns without fuel. Seen from far off.";
    /// <summary>Late-game investment (user 2026-11-30): pays back after three Repositories.</summary>
    private const int SafePrice = 300;
    private const float SafeDisplayScale = 1f;
    private const string SafeDescription = "Works only bolted to the Carrier. Holds a fresh $100 note at every Repository.";
    /// <summary>User 2026-11-30. Stands on Shop_Podium, mic to the crew (model mic side is -Z).</summary>
    private const int LoudspeakerPrice = 350;
    private const string LoudspeakerDescription = "A public address stand. One Contributor speaks; the horns carry the voice some 300 m.";
    /// <summary>Packs stand on the riser, label to the crew (model front is -Z), leaning back a little.</summary>
    private static readonly Vector3 PackDisplayEuler = new(-8f, 180f, 0f);
    /// <summary>Display copies only, on top of the already oversized model (K_PACK 1.7): ~1.9x a real pack on the stand.</summary>
    private const float PackDisplayScale = 1.1f;
    /// <summary>Hooks lie flat on the table, blade toward the crew, turned 50 deg counterclockwise seen from above.</summary>
    private static readonly Vector3 HookDisplayEuler = new(0f, 40f, 90f);

    // Kit module -> what it is and what it sells by default (pedestals that sell several categories are rebound by the layout).
    private static readonly Dictionary<string, (Type Component, ShopCategory Category)> Props = new()
    {
        ["Shop_Plinth"] = (typeof(ShopStand), ShopCategory.Knives),
        ["Shop_Table"] = (typeof(ShopStand), ShopCategory.Flashlights),
        ["Shop_HatStand"] = (typeof(ShopStand), ShopCategory.Hats),
        ["Shop_Vitrine"] = (typeof(ShopStand), ShopCategory.Harpoon),
        [PodiumModule] = (typeof(ShopStand), ShopCategory.Loudspeakers),
        ["Shop_TobaccoStand"] = (typeof(ShopStand), ShopCategory.Cigarettes),
        ["Shop_DispenserCoal"] = (typeof(ShopDispenser), ShopCategory.CoalDispenser),
        ["Shop_DispenserAdrenalin"] = (typeof(ShopDispenser), ShopCategory.AdrenalinDispenser),
        ["Shop_CoalBox"] = (typeof(ShopCoalBox), default),
        ["Shop_AdvisoryBoard"] = (typeof(RouteAdvisoryBoard), default),
    };

    private const string SheetMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/Paper/M_PaperSheet.mat";
    private const string ReadingMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/Paper/M_PaperSheet_Reading.mat";
    private static readonly Vector2 SheetSize = new(0.34f, 0.48f);
    /// <summary>Title print is 16 paper-font cells + a 2 px border: 132 x 20 px.</summary>
    private static readonly Vector2 TitleSize = new(0.92f, 0.139f);

    // Hat prefab -> shop title, perk text (machine voice, no numbers) and perk values. Applied only where unset.
    private static readonly Dictionary<string, (string Title, string Description, float Heat, float Sprint, float Walk, float Owl)> Hats = new()
    {
        ["Ushanka"] = ("FUR HAT", "Fur ear flaps. The cold takes longer to reach you.", 0.8f, 1f, 1f, 0f),
        ["WinterHat"] = ("WINTER HAT", "Light knit. Running tires you less.", 1f, 0.8f, 1f, 0f),
        ["Helmet"] = ("HELMET", "Hard shell. May turn a fatal blow from above.", 1f, 1f, 1f, 0.4f),
        ["CatCap"] = ("CAT CAP", "Soft ears. Your step is a little quicker.", 1f, 1f, 1.06f, 0f),
    };

    [MenuItem("IRON MAW/Economy/Setup Station Shop")]
    public static void Setup()
    {
        StationShopSettingsSO settings = EnsureSettings();
        EnsureGrappleHooks(settings);
        EnsureCigarettes(settings);
        EnsureCoffins(settings);
        EnsureBeacons(settings);
        EnsureSafes(settings);
        EnsureLoudspeakers(settings);
        SetStartingBalance(settings);
        SetupHats();
        RunSystemsBuilder.Edit(root => SetupRunSystems(RunSystemsBuilder.Area(root, RunSystemsBuilder.Economy)));
        AssetDatabase.SaveAssets();
        StationKitBuilder.RebuildModules(ShopModulePrefix);
        Debug.Log($"[{nameof(StationShopSetupBuilder)}] Station shop set up.");
    }

    /// <summary>RunSystems/Economy: the networked shop next to the wallet.</summary>
    public static void SetupRunSystems(GameObject root)
    {
        StationShop shop = root.TryGetComponent(out StationShop existing) ? existing : root.AddComponent<StationShop>();
        var so = new SerializedObject(shop);
        so.FindProperty("_settings").objectReferenceValue = EnsureSettings();
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    /// <summary>Shop_* module instance: its counter / coal box component, spots and CRT price sign. No-op for other modules.</summary>
    public static void SetupShopProp(GameObject instance)
    {
        string module = instance.name.Replace("(Clone)", string.Empty).Trim();
        if (!Props.TryGetValue(module, out var prop)) return;

        Component component = instance.GetComponent(prop.Component) ?? instance.AddComponent(prop.Component);
        if (component is RouteAdvisoryBoard board)
        {
            SetupAdvisoryBoard(instance, module, board);
            return;
        }
        if (component is ShopCoalBox box)
        {
            box.EditorSetup(FindSocket(instance, module, "Fill", 1));
            EditorUtility.SetDirty(box);
            return;
        }

        var spots = new List<Transform>();
        for (int n = 1; ; n++)
        {
            Transform spot = FindSocket(instance, module, "Spot", n);
            if (spot == null) break;
            spots.Add(spot);
        }
        if (spots.Count == 0) Debug.LogError($"[{nameof(StationShopSetupBuilder)}] {module}: no *_Spot#_Socket, nothing will be on display.");

        ShopPriceSign sign = AttachSign(instance, module);
        var counter = (ShopCounter)component;
        counter.EditorSetup(prop.Category, spots.ToArray(), sign);
        EditorUtility.SetDirty(counter);
    }

    /// <summary>The kit's Shop_PriceSign model on the module's Sign socket, with its CRT face component and a box collider.</summary>
    private static ShopPriceSign AttachSign(GameObject instance, string module)
    {
        Transform socket = FindSocket(instance, module, "Sign", 1);
        if (socket == null)
        {
            Debug.LogError($"[{nameof(StationShopSetupBuilder)}] {module}: no *_Sign1_Socket, no price sign.");
            return null;
        }
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(SignModelPath);
        if (model == null)
        {
            Debug.LogError($"[{nameof(StationShopSetupBuilder)}] {SignModelPath} is missing (export Shop_PriceSign from the station kit).");
            return null;
        }

        Transform old = socket.Find(SignModule);
        if (old != null) UnityEngine.Object.DestroyImmediate(old.gameObject);
        var sign = (GameObject)PrefabUtility.InstantiatePrefab(model, socket);
        sign.name = SignModule;
        // The vitrine's stanchion: the post stands 5 cm behind the plate and the CRT's 12 cm back hump read as a gap
        // between post and screen. Push the sign back so the hump swallows the post top and the cabinet rests 2 cm
        // proud of the plate (no coplanar faces).
        Vector3 offset = module is VitrineModule or PodiumModule ?new Vector3(0f, 0f, -VitrineSignSetBack) : Vector3.zero;
        sign.transform.SetLocalPositionAndRotation(offset, Quaternion.identity);
        sign.transform.localScale = Vector3.one;

        foreach (MeshRenderer r in sign.GetComponentsInChildren<MeshRenderer>(true))
        {
            r.shadowCastingMode = ShadowCastingMode.On;
            r.receiveShadows = true;
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }
        if (sign.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null)
        {
            BoxCollider box = sign.AddComponent<BoxCollider>();
            box.center = filter.sharedMesh.bounds.center;
            box.size = filter.sharedMesh.bounds.size;
        }

        ShopPriceSign screen = sign.AddComponent<ShopPriceSign>();
        var so = new SerializedObject(screen);
        so.FindProperty("_glass").objectReferenceValue = FindSocket(sign, SignModule, "Glass", 1);
        so.FindProperty("_font").objectReferenceValue = AssetDatabase.LoadAssetAtPath<PaperFontSO>(PaperFontPath);
        so.FindProperty("_material").objectReferenceValue = AssetDatabase.LoadAssetAtPath<Material>(CrtMaterialPath);
        so.ApplyModifiedPropertiesWithoutUndo();
        if (so.FindProperty("_glass").objectReferenceValue == null)
            Debug.LogError($"[{nameof(StationShopSetupBuilder)}] {SignModule}: no *_Glass1_Socket, the price sign stays dark.");
        return screen;
    }

    /// <summary>
    /// Route Advisory board: the condition sheet (Sheet1, the left one seen from the track), the static sheet (Sheet2)
    /// and the title print (Title1), each a quad on its socket facing the track; the sheets get a thin aim box on the
    /// item layer (players walk through it).
    /// </summary>
    private static void SetupAdvisoryBoard(GameObject instance, string module, RouteAdvisoryBoard board)
    {
        var sheetMaterial = AssetDatabase.LoadAssetAtPath<Material>(SheetMaterialPath);
        AdvisorySheetTarget condition = AddSheet(instance, module, board, "Sheet", 1, "ConditionSheet", sheetMaterial, true);
        AdvisorySheetTarget staticSheet = AddSheet(instance, module, board, "Sheet", 2, "StaticSheet", sheetMaterial, false);
        MeshRenderer title = AddQuad(FindSocket(instance, module, "Title", 1), "TitlePrint", TitleSize, sheetMaterial, out _);
        if (title == null) Debug.LogError($"[{nameof(StationShopSetupBuilder)}] {module}: no *_Title1_Socket, no title print.");
        board.EditorSetup(condition, staticSheet, title, AssetDatabase.LoadAssetAtPath<PaperFontSO>(PaperFontPath),
            AssetDatabase.LoadAssetAtPath<Material>(ReadingMaterialPath));
        EditorUtility.SetDirty(board);
    }

    private static AdvisorySheetTarget AddSheet(GameObject instance, string module, RouteAdvisoryBoard board, string tag, int n,
        string name, Material material, bool isCondition)
    {
        MeshRenderer renderer = AddQuad(FindSocket(instance, module, tag, n), name, SheetSize, material, out GameObject go);
        if (renderer == null)
        {
            Debug.LogError($"[{nameof(StationShopSetupBuilder)}] {module}: no *_{tag}{n}_Socket, the sheet is missing.");
            return null;
        }
        int layer = LayerMask.NameToLayer("WorldItem");
        go.layer = layer >= 0 ? layer : 0;
        BoxCollider box = go.AddComponent<BoxCollider>();
        box.size = new Vector3(1f, 1f, 0.06f);
        AdvisorySheetTarget target = go.AddComponent<AdvisorySheetTarget>();
        target.EditorSetup(board, renderer, isCondition);
        return target;
    }

    /// <summary>A quad on <paramref name="socket"/> facing the socket's +Z (the track), replaced on every rebuild.</summary>
    private static MeshRenderer AddQuad(Transform socket, string name, Vector2 size, Material material, out GameObject go)
    {
        go = null;
        if (socket == null) return null;
        Transform old = socket.Find(name);
        if (old != null) UnityEngine.Object.DestroyImmediate(old.gameObject);
        go = new GameObject(name);
        go.transform.SetParent(socket, false);
        // The built-in quad faces -Z: turned half round it faces the track, its texture not mirrored.
        go.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.Euler(0f, 180f, 0f));
        go.transform.localScale = new Vector3(size.x, size.y, 1f);
        go.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
        var renderer = go.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.lightProbeUsage = LightProbeUsage.Off;
        renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        return renderer;
    }

    private static Transform FindSocket(GameObject root, string module, string tag, int n) =>
        root.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == $"{module}_{tag}{n}_Socket");

    // ─── Settings ────────────────────────────────────────────────────────────

    private static StationShopSettingsSO EnsureSettings()
    {
        var settings = AssetDatabase.LoadAssetAtPath<StationShopSettingsSO>(SettingsPath);
        if (settings != null) return settings;

        settings = ScriptableObject.CreateInstance<StationShopSettingsSO>();
        AssetDatabase.CreateAsset(settings, SettingsPath);
        FillDefaults(settings);
        EditorUtility.SetDirty(settings);
        Debug.Log($"[{nameof(StationShopSetupBuilder)}] Created {SettingsPath} with the default catalog.");
        return settings;
    }

    /// <summary>The first catalog. Prices are a first guess: no loot exists on the legs yet to measure income against.</summary>
    private static void FillDefaults(StationShopSettingsSO settings)
    {
        var so = new SerializedObject(settings);
        SerializedProperty pedestals = so.FindProperty("_pedestals");
        pedestals.arraySize = 0;
        AddPedestal(pedestals, ShopCategory.Harpoon, "HARPOON LAUNCHER", "Mounts on the Carrier. Retrieves what is out of reach.",
            new[] { "Deployables/HarpoonLauncher" }, 1800, 1, 1, false, new Vector3(0f, 90f, 0f), 0f);
        AddPedestal(pedestals, ShopCategory.Hats, "HAT", string.Empty,
            new[] { "Hats/CatCap", "Hats/Helmet", "Hats/Ushanka", "Hats/WinterHat" }, 90, 0, 2, true, Vector3.zero, 0.45f);
        AddPedestal(pedestals, ShopCategory.Flashlights, "FLASHLIGHT", "Portable light. One per Contributor is advised.",
            new[] { "Instruments/Flashlight" }, 40, 4, 4, false, Vector3.zero, 0f);
        AddPedestal(pedestals, ShopCategory.GrappleHooks, "GRAPPLE HOOK", "Thrown on a line. Pulls back what lies out of reach.",
            new[] { "Instruments/GrappleHook" }, 40 + HookOverFlashlight, StartingHooks, 4, false, HookDisplayEuler, 0f);
        AddPedestal(pedestals, ShopCategory.Knives, "KNIFE", "Cutting tool. Meat feeds the furnace.",
            new[] { "Instruments/Knife" }, 60, 1, 3, false, Vector3.zero, 0f);
        AddPedestal(pedestals, ShopCategory.Pouches, "POUCH", "Scoops up five small items and carries them in one hand.",
            new[] { "Instruments/Pouch" }, 450, 1, 2, false, Vector3.zero, 0f);

        SerializedProperty dispensers = so.FindProperty("_dispensers");
        dispensers.arraySize = 0;
        AddDispenser(dispensers, ShopCategory.CoalDispenser, "COAL", "Furnace fuel. Exempt from inflation. Dearer with each issue at this Repository; the price resets at the next.",
            "Fuel/CoalSmall", 70, 15, 1.06f);
        AddDispenser(dispensers, ShopCategory.AdrenalinDispenser, "ADRENALIN", "Injection: speed, stamina, warmth. Dearer with each issue at this Repository only.",
            "Consumable/Adrenalin", 90, 20, 1.08f);

        so.FindProperty("_coalSmall").objectReferenceValue = LoadItem("Fuel/CoalSmall");
        so.FindProperty("_coalBig").objectReferenceValue = LoadItem("Fuel/CoalBig");
        so.FindProperty("_bonusPack").objectReferenceValue = LoadItem("Consumable/CigarettePack");
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void AddPedestal(SerializedProperty list, ShopCategory category, string title, string description, string[] prefabs,
        int price, int min, int max, bool distinct, Vector3 euler, float sink)
    {
        list.arraySize++;
        SerializedProperty e = list.GetArrayElementAtIndex(list.arraySize - 1);
        e.FindPropertyRelative(nameof(ShopGoods.Category)).enumValueIndex = (int)category;
        e.FindPropertyRelative(nameof(ShopGoods.Title)).stringValue = title;
        e.FindPropertyRelative(nameof(ShopGoods.Description)).stringValue = description;
        SerializedProperty items = e.FindPropertyRelative(nameof(ShopGoods.Prefabs));
        items.arraySize = prefabs.Length;
        for (int i = 0; i < prefabs.Length; i++) items.GetArrayElementAtIndex(i).objectReferenceValue = LoadItem(prefabs[i]);
        e.FindPropertyRelative(nameof(ShopGoods.Price)).intValue = price;
        e.FindPropertyRelative(nameof(ShopGoods.MinCount)).intValue = min;
        e.FindPropertyRelative(nameof(ShopGoods.MaxCount)).intValue = max;
        e.FindPropertyRelative(nameof(ShopGoods.DistinctPrefabs)).boolValue = distinct;
        e.FindPropertyRelative(nameof(ShopGoods.DisplayEuler)).vector3Value = euler;
        e.FindPropertyRelative(nameof(ShopGoods.DisplaySink)).floatValue = sink;
        e.FindPropertyRelative(nameof(ShopGoods.DisplayScale)).floatValue = 1f;
    }

    private static void AddDispenser(SerializedProperty list, ShopCategory category, string title, string description, string prefab,
        int basePrice, int step, float growth)
    {
        list.arraySize++;
        SerializedProperty e = list.GetArrayElementAtIndex(list.arraySize - 1);
        e.FindPropertyRelative(nameof(ShopDispenserGoods.Category)).enumValueIndex = (int)category;
        e.FindPropertyRelative(nameof(ShopDispenserGoods.Title)).stringValue = title;
        e.FindPropertyRelative(nameof(ShopDispenserGoods.Description)).stringValue = description;
        e.FindPropertyRelative(nameof(ShopDispenserGoods.Prefab)).objectReferenceValue = LoadItem(prefab);
        e.FindPropertyRelative(nameof(ShopDispenserGoods.BasePrice)).intValue = basePrice;
        e.FindPropertyRelative(nameof(ShopDispenserGoods.PriceStep)).intValue = step;
        e.FindPropertyRelative(nameof(ShopDispenserGoods.PriceGrowth)).floatValue = growth;
    }

    private static HeldItemBase LoadItem(string path)
    {
        var go = AssetDatabase.LoadAssetAtPath<GameObject>($"{ItemFolder}/{path}.prefab");
        HeldItemBase item = go != null ? go.GetComponent<HeldItemBase>() : null;
        if (item == null) Debug.LogError($"[{nameof(StationShopSetupBuilder)}] {ItemFolder}/{path}.prefab: missing or not a held item.");
        return item;
    }

    /// <summary>Grapple hook goods on an existing catalog (added 2026-11-06): 3-4 on a table, a flashlight + 10.</summary>
    private static void EnsureGrappleHooks(StationShopSettingsSO settings)
    {
        if (settings.GetPedestal(ShopCategory.GrappleHooks) != null) return;
        ShopGoods flashlights = settings.GetPedestal(ShopCategory.Flashlights);
        int price = (flashlights != null ? flashlights.Price : 40) + HookOverFlashlight;
        var so = new SerializedObject(settings);
        AddPedestal(so.FindProperty("_pedestals"), ShopCategory.GrappleHooks, "GRAPPLE HOOK", "Thrown on a line. Pulls back what lies out of reach.",
            new[] { "Instruments/GrappleHook" }, price, StartingHooks, 4, false, HookDisplayEuler, 0f);
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(settings);
    }

    /// <summary>Coffin Carrier good on an existing catalog (added 2026-11-29): one per vitrine, half the launcher's price.</summary>
    private static void EnsureCoffins(StationShopSettingsSO settings)
    {
        if (settings.GetPedestal(ShopCategory.Coffins) != null) return;
        var so = new SerializedObject(settings);
        AddPedestal(so.FindProperty("_pedestals"), ShopCategory.Coffins, "COFFIN", CoffinDescription,
            new[] { "Deployables/Coffin" }, CoffinPrice, 1, 1, false, new Vector3(0f, 90f, 0f), 0f);
        SerializedProperty list = so.FindProperty("_pedestals");
        list.GetArrayElementAtIndex(list.arraySize - 1).FindPropertyRelative(nameof(ShopGoods.DisplayScale)).floatValue = CoffinDisplayScale;
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(settings);
    }

    /// <summary>Beacon Carrier good on an existing catalog (added 2026-11-30): one per vitrine, a third of a coffin.
    /// Stands upright at real size (user 2026-11-30); an existing row gets the pose updated.</summary>
    private static void EnsureBeacons(StationShopSettingsSO settings)
    {
        var so = new SerializedObject(settings);
        SerializedProperty list = so.FindProperty("_pedestals");
        if (settings.GetPedestal(ShopCategory.Beacons) == null)
            AddPedestal(list, ShopCategory.Beacons, "BEACON", BeaconDescription,
                new[] { "Deployables/Beacon" }, BeaconPrice, 1, 1, false, Vector3.zero, 0f);
        for (int i = 0; i < list.arraySize; i++)
        {
            SerializedProperty e = list.GetArrayElementAtIndex(i);
            if (e.FindPropertyRelative(nameof(ShopGoods.Category)).enumValueIndex != (int)ShopCategory.Beacons) continue;
            e.FindPropertyRelative(nameof(ShopGoods.DisplayEuler)).vector3Value = Vector3.zero;
            e.FindPropertyRelative(nameof(ShopGoods.DisplayScale)).floatValue = BeaconDisplayScale;
        }
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(settings);
    }

    /// <summary>Safe Carrier good on an existing catalog (added 2026-11-30): one per vitrine, door to the crew.</summary>
    private static void EnsureSafes(StationShopSettingsSO settings)
    {
        if (settings.GetPedestal(ShopCategory.Safes) != null) return;
        var so = new SerializedObject(settings);
        AddPedestal(so.FindProperty("_pedestals"), ShopCategory.Safes, "SAFE", SafeDescription,
            new[] { "Deployables/Safe" }, SafePrice, 1, 1, false, Vector3.zero, 0f);
        SerializedProperty list = so.FindProperty("_pedestals");
        list.GetArrayElementAtIndex(list.arraySize - 1).FindPropertyRelative(nameof(ShopGoods.DisplayScale)).floatValue = SafeDisplayScale;
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(settings);
    }

    /// <summary>Loudspeaker Carrier good (added 2026-11-30): one per Shop_Podium, real size, mic to the crew.</summary>
    private static void EnsureLoudspeakers(StationShopSettingsSO settings)
    {
        if (settings.GetPedestal(ShopCategory.Loudspeakers) != null) return;
        var so = new SerializedObject(settings);
        AddPedestal(so.FindProperty("_pedestals"), ShopCategory.Loudspeakers, "LOUDSPEAKER", LoudspeakerDescription,
            new[] { "Deployables/Loudspeaker" }, LoudspeakerPrice, 1, 1, false, Vector3.zero, 0f);
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(settings);
    }

    /// <summary>Cigarette goods on an existing catalog (added 2026-11-20): 1-4 packs on the tobacco stand, 110 each.</summary>
    private static void EnsureCigarettes(StationShopSettingsSO settings)
    {
        if (settings.GetPedestal(ShopCategory.Cigarettes) != null) return;
        var so = new SerializedObject(settings);
        AddPedestal(so.FindProperty("_pedestals"), ShopCategory.Cigarettes, "CIGARETTES", CigarettesDescription,
            new[] { "Consumable/CigarettePack" }, CigarettesPrice, 1, 4, false, PackDisplayEuler, 0f);
        SerializedProperty list = so.FindProperty("_pedestals");
        list.GetArrayElementAtIndex(list.arraySize - 1).FindPropertyRelative(nameof(ShopGoods.DisplayScale)).floatValue = PackDisplayScale;
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(settings);
    }

    /// <summary>Crew start = StartingHooks hooks + StartingFlashlights flashlights at the first station, StartingSpare left.</summary>
    private static void SetStartingBalance(StationShopSettingsSO settings)
    {
        ShopGoods flashlights = settings.GetPedestal(ShopCategory.Flashlights);
        ShopGoods hooks = settings.GetPedestal(ShopCategory.GrappleHooks);
        var economy = AssetDatabase.LoadAssetAtPath<EconomySettingsSO>(EconomySetupBuilder.SettingsPath);
        if (flashlights == null || hooks == null || economy == null)
        {
            Debug.LogError($"[{nameof(StationShopSetupBuilder)}] No flashlight or hook goods or no EconomySettings: starting balance not set.");
            return;
        }
        var so = new SerializedObject(economy);
        so.FindProperty("_startingBalance").intValue =
            hooks.Price * StartingHooks + flashlights.Price * StartingFlashlights + StartingSpare;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void SetupHats(bool force = false)
    {
        foreach (var kv in Hats)
        {
            string path = $"{ItemFolder}/Hats/{kv.Key}.prefab";
            GameObject root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                if (!root.TryGetComponent(out Hat hat))
                {
                    Debug.LogError($"[{nameof(StationShopSetupBuilder)}] {path} has no Hat.");
                    continue;
                }
                var so = new SerializedObject(hat);
                SerializedProperty title = so.FindProperty("_shopTitle");
                if (!force && !string.IsNullOrEmpty(title.stringValue) && title.stringValue != "HAT") continue; // already authored
                title.stringValue = kv.Value.Title;
                so.FindProperty("_shopDescription").stringValue = kv.Value.Description;
                SerializedProperty perks = so.FindProperty("_perks");
                perks.FindPropertyRelative("_heatLossMultiplier").floatValue = kv.Value.Heat;
                perks.FindPropertyRelative("_sprintDrainMultiplier").floatValue = kv.Value.Sprint;
                perks.FindPropertyRelative("_walkSpeedMultiplier").floatValue = kv.Value.Walk;
                perks.FindPropertyRelative("_owlSurviveChance").floatValue = kv.Value.Owl;
                so.ApplyModifiedPropertiesWithoutUndo();
                PrefabUtility.SaveAsPrefabAsset(root, path);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }
    }
}
