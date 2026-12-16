using Avgurenok.Gameplay;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// IRON MAW/Route/Setup Leg Rules: creates Settings/Route/LegRules.asset (tutorial leg 0 profile, only when missing) and wires
    /// the leg systems on RunSystems.prefab: StationDirector rules, RescueCoalDrop, LegLootSpawner, LegTelemetry, PlayerRunStatsRecorder; on Locomotive.prefab the
    /// spare manual in the cab. Idempotent. "Reset Leg 0 Profile" rewrites the tutorial profile from the code below.
    /// </summary>
    public static class LegRulesSetupBuilder
    {
        private const string RulesPath = "Assets/_AlexAvgurenok/Settings/Route/LegRules.asset";
        private const string LocomotivePath = "Assets/_AlexAvgurenok/Prefabs/Locomotive.prefab";
        private const string CratePath = "Assets/_AlexAvgurenok/Procedural/Stations/Modules/Shop_CoalBox.prefab";
        private const string SmokeMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/_Particles/ParticlesSmoke/Mat_ParticlesSmoke.mat";
        private const string ChimneySmokeMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/_Particles/ParticlesSmoke/Mat_ChimneySmoke.mat";
        private const string WhiteSmokeTexturePath = "Assets/_AlexAvgurenok/Materials&Textures/_Particles/ParticlesSmoke/Textures/T_ParticlesSmoke_White.png";
        private const string RescueSmokeMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/_Particles/ParticlesSmoke/Mat_RescueCrateSmoke.mat";
        private const string SheetPath = PaperAssetsBuilder.SheetPrefabPath;
        private const string ItemsRoot = "Assets/_AlexAvgurenok/Prefabs/HeldItems/";
        private const string HiddenLootPath = "Assets/_AlexAvgurenok/Settings/Procedural/StationHiddenLoot.asset";
        private const string SpotName = "SpareManualSpot";

        // Spot in the cab, hand-placed in Locomotive.prefab and copied here (Locomotive root space).
        private static readonly Vector3 SpotPosition = new(0.4f, 3.449f, 3.233f);

        [MenuItem("IRON MAW/Route/Setup Leg Rules")]
        public static void Setup() => Run(resetTutorial: false);

        [MenuItem("IRON MAW/Route/Reset Leg 0 Profile")]
        public static void ResetTutorial() => Run(resetTutorial: true);

        private static void Run(bool resetTutorial)
        {
            LegRulesSO rules = AssetDatabase.LoadAssetAtPath<LegRulesSO>(RulesPath);
            if (rules == null)
            {
                rules = ScriptableObject.CreateInstance<LegRulesSO>();
                AssetDatabase.CreateAsset(rules, RulesPath);
                resetTutorial = true;
            }
            if (resetTutorial)
            {
                rules.EditorSetup(new LegProfile(), new[] { TutorialLeg() });
                EditorUtility.SetDirty(rules);
                AssetDatabase.SaveAssets();
            }

            WireGenerator(rules);

            bool wired = false;
            RunSystemsBuilder.Edit(run =>
            {
                GameObject route = RunSystemsBuilder.Area(run, RunSystemsBuilder.Route);
                if (!route.TryGetComponent(out StationDirector stations))
                {
                    Debug.LogError($"[{nameof(LegRulesSetupBuilder)}] RunSystems has no StationDirector: run IRON MAW/Run/Rebuild Run Systems first.");
                    return;
                }
                stations.EditorSetLegRules(rules);

                GetOrAdd<RescueCoalDrop>(route).EditorSetup(
                    Load<GameObject>(CratePath).GetComponent<ShopCoalBox>(),
                    Item("Fuel/CoalSmall"),
                    Load<Material>(SmokeMaterialPath),
                    RescueSmokeMaterial());
                GetOrAdd<LegLootSpawner>(route);
                GetOrAdd<StationHiddenLoot>(route).EditorSetup(HiddenLootSettings());
                GameObject telemetry = RunSystemsBuilder.Area(run, RunSystemsBuilder.Telemetry);
                GetOrAdd<LegTelemetry>(telemetry);
                GetOrAdd<PlayerRunStatsRecorder>(telemetry);
                wired = true;
            });
            if (!wired) return;

            GameObject root = PrefabUtility.LoadPrefabContents(LocomotivePath);
            try
            {
                Transform spot = root.transform.Find(SpotName);
                if (spot == null)
                {
                    spot = new GameObject(SpotName).transform;
                    spot.SetParent(root.transform, false);
                }
                // +Z = out of the wall into the cab, +Y = page top (hand-placed: identity rotation).
                spot.SetLocalPositionAndRotation(SpotPosition, Quaternion.identity);
                GetOrAdd<SpareManualPlacer>(root).EditorSetup(Load<GameObject>(SheetPath).GetComponent<PaperSheet>(), spot);

                PrefabUtility.SaveAsPrefabAsset(root, LocomotivePath);
                Debug.Log($"[{nameof(LegRulesSetupBuilder)}] Leg rules wired on RunSystems.prefab and Locomotive.prefab{(resetTutorial ? ", leg 0 profile written" : "")}.");
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        /// <summary>
        /// Tutorial leg (S0 -> S1, ~900 m): cold, the train and pickups only. The free box at S0 holds 2 CoalSmall (32),
        /// the lever wants 30; the train holds 8.5 m/s down to pressure 15 then slows sharply, so it runs dry
        /// ~478 m past the exit gate (measured in Play). The hook gallery (4 lumps at 6..15 m to the side) lets a crew that catches them
        /// on the move never stop; the heap where the train dies covers anyone who caught none. Turns make the leg longer
        /// than its 900 m target on some seeds (up to ~1600 m), so that heap is sized at spawn from the real distance left. Remnants teach burn-or-sell; full clear stays far
        /// below the S1 harpoon price.
        /// </summary>
        private static LegProfile TutorialLeg()
        {
            HeldItemBase coal = Item("Fuel/CoalSmall");
            return new LegProfile
            {
                Leg = 0,
                Persecutor = false,
                Owl = false,
                Hunter = false,
                MeatDogs = false,
                // Loss x1.5 down to 65, x0.5 to 20, x0.2 below: about 2.1x the time to freeze of a normal leg.
                HeatLossBands = new[]
                {
                    new HeatLossBand { BelowWarmth = 100f, Multiplier = 1.5f },
                    new HeatLossBand { BelowWarmth = 65f, Multiplier = 0.5f },
                    new HeatLossBand { BelowWarmth = 20f, Multiplier = 0.2f },
                },
                RescueCrate = true,
                Loot = new[]
                {
                    Entry(coal, 60f, -7f, 1, "Hook 1: close, land side, train at full speed"),
                    Entry(coal, 130f, -11f, 1, "Hook 2: land side"),
                    Entry(Item("Remnants/Boot"), 180f, -10f, 1, "First Remnant: small, hookable"),
                    Entry(coal, 300f, -14f, 1, "Hook 3: the train starts to slow"),
                    Entry(coal, 390f, -17f, 1, "Hook 4: near the 20 m tear, train crawling"),
                    // All loot lies left of the rails (the land). Both sit in forest-free zones.
                    Entry(coal, 478f, -6f, 3, "Crate where a crew that caught nothing runs dry (~478 m); grows to finish the leg",
                          finishLeg: true, inCrate: true, beacon: true),
                    Entry(Item("Remnants/Barrel"), 484f, -9f, 1, "Burn (2 coal) or sell (80), land side"),
                    Entry(Item("Remnants/PaintCan"), 520f, -11f, 1, "Walk-up Remnant"),
                    Entry(Item("Remnants/WoodBoxBig"), 600f, -13f, 1, "Big carry: hold E, slow walk"),
                },
            };
        }

        /// <summary>The world generator (Game.unity) needs the rules too: forest-free zones and loot crates.</summary>
        private static void WireGenerator(LegRulesSO rules)
        {
            RailroadGenerator generator = Object.FindAnyObjectByType<RailroadGenerator>(FindObjectsInactive.Include);
            if (generator == null)
            {
                Debug.LogWarning($"[{nameof(LegRulesSetupBuilder)}] Game.unity is not open: RailroadGenerator not wired (open it and rerun).");
                return;
            }
            generator.EditorSetLegLoot(rules, Load<GameObject>(CratePath).GetComponent<ShopCoalBox>(),
                Load<GameObject>("Assets/_AlexAvgurenok/Prefabs/Buildings/BeaconMast.prefab"));
            EditorUtility.SetDirty(generator);
            UnityEditor.SceneManagement.EditorSceneManager.SaveScene(generator.gameObject.scene);
        }

        private static LegLootEntry Entry(HeldItemBase prefab, float along, float side, int count, string note,
            bool finishLeg = false, bool inCrate = false, bool beacon = false) =>
            new()
            {
                Prefab = prefab, AlongMeters = along, SideMeters = side, Count = count, Spread = 0.9f, Note = note,
                FinishLeg = finishLeg, InCrate = inCrate, ClearRadius = inCrate ? 6f : 4f, MarkWithBeacon = beacon,
            };

        /// <summary>
        /// Settings/Procedural/StationHiddenLoot.asset, table rewritten on every run. Weights sum ~104: branches and the cheapest Remnants
        /// most of the time, small coal a bit less, pricier things rarer with value. Mean 2.5 items per station, so the
        /// wood box (2.9) turns up about once in 14 stations.
        /// </summary>
        private static StationHiddenLootSO HiddenLootSettings()
        {
            var so = AssetDatabase.LoadAssetAtPath<StationHiddenLootSO>(HiddenLootPath);
            if (so == null)
            {
                so = ScriptableObject.CreateInstance<StationHiddenLootSO>();
                AssetDatabase.CreateAsset(so, HiddenLootPath);
            }
            so.EditorSetTable(new[]
            {
                Loot("Fuel/BranchSmall", 28f), Loot("Fuel/BranchBig", 18f), Loot("Remnants/Towel", 14f),
                Loot("Fuel/CoalSmall", 13f), Loot("Remnants/Boot", 9f), Loot("Remnants/PaintCan", 6f),
                Loot("Fuel/CoalBig", 4f), Loot("Remnants/Cement", 3.5f), Loot("Remnants/Barrel", 3.2f),
                Loot("Remnants/BrokenWheel", 3f), Loot("Remnants/WoodBoxBig", 2.9f),
            });
            EditorUtility.SetDirty(so);
            AssetDatabase.SaveAssetIfDirty(so);
            return so;
        }

        private static LandmarkLootEntry Loot(string path, float weight) => new() { Prefab = Item(path), Weight = weight };

        private static HeldItemBase Item(string path)
        {
            var prefab = Load<GameObject>(ItemsRoot + path + ".prefab");
            return prefab != null ? prefab.GetComponent<HeldItemBase>() : null;
        }

        /// <summary>
        /// Rescue crate smoke: the chimney smoke material made Unlit on the white smoke texture with an HDR flare red, so the
        /// red glows in the dark like a signal flare. Created once; texture, color and Unlit are re-applied on every run.
        /// </summary>
        private static Material RescueSmokeMaterial()
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(RescueSmokeMaterialPath);
            if (material == null)
            {
                material = new Material(Load<Material>(ChimneySmokeMaterialPath)) { name = "Mat_RescueCrateSmoke" };
                AssetDatabase.CreateAsset(material, RescueSmokeMaterialPath);
            }
            Texture2D white = Load<Texture2D>(WhiteSmokeTexturePath);
            material.SetTexture("_BaseMap", white);
            material.SetTexture("_MainTex", white);
            material.SetColor("_BaseColor", FlareRed);
            material.SetFloat("_Unlit", 1f);
            material.EnableKeyword("_PSX_UNLIT");
            EditorUtility.SetDirty(material);
            AssetDatabase.SaveAssetIfDirty(material);
            return material;
        }

        // HDR: x particle color (bright red) x the plume's fade; above 1 so the core glows at night.
        private static readonly Color FlareRed = new(2.2f, 0.32f, 0.22f, 1f);

        private static T Load<T>(string path) where T : Object
        {
            var asset = AssetDatabase.LoadAssetAtPath<T>(path);
            if (asset == null) Debug.LogError($"[{nameof(LegRulesSetupBuilder)}] Missing asset: {path}");
            return asset;
        }

        private static T GetOrAdd<T>(GameObject go) where T : Component =>
            go.TryGetComponent(out T existing) ? existing : go.AddComponent<T>();
    }
}
