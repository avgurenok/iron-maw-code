using System.Collections.Generic;
using System.Linq;
using Avgurenok.Gameplay;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using VolumetricFogAndMist2;

namespace Avgurenok.Editor.Route
{
    /// <summary>
    /// IRON MAW/Route/Setup Leg Conditions (idempotent): the condition assets and their settings (created with the first
    /// tuning only when missing; tuning is never overwritten), condition fog profiles (copies of the street profile),
    /// the breath and crater smoke profiles, the starfall FX prefab and materials, LegConditionDirector /
    /// LegConditionEnvironment / StarfallDirector on RunSystems/Route, the LegRules reference, and the cigarette's smoke
    /// profile. The board itself is the kit module Shop_AdvisoryBoard (StationShopSetupBuilder.SetupAdvisoryBoard).
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class LegConditionSetupBuilder
    {
        private const string Root = "Assets/_AlexAvgurenok";
        private const string Folder = Root + "/Settings/LegConditions";
        public const string SettingsPath = Root + "/Settings/LegConditions/LegConditions.asset";
        private const string LegRulesPath = Root + "/Settings/Route/LegRules.asset";
        private const string AnomaliesPath = Root + "/Settings/Items/AnomalousRemnants.asset";
        private const string FieldLootPath = Root + "/Settings/Procedural/FieldLoot.asset";
        private const string FogFolder = Root + "/Settings/Volumetric";
        private const string StreetFogPath = FogFolder + "/FogProfile_Exterior.asset";
        private const string MaterialFolder = Root + "/Materials&Textures/Starfall";
        private const string TrailMaterialPath = MaterialFolder + "/Mat_StarfallTrail.mat";
        private const string ColumnMaterialPath = MaterialFolder + "/Mat_StarfallColumn.mat";
        private const string HaloMaterialPath = MaterialFolder + "/Mat_StarfallHalo.mat";
        private const string CraterMaterialPath = MaterialFolder + "/Mat_StarfallCrater.mat";
        private const string FxPrefabPath = Root + "/Prefabs/Route/StarfallFx.prefab";
        private const string CraterSmokePath = SmokePuffProfileAssets.Folder + "/SmokePuff_Crater.asset";
        private const string CigarettePrefabPath = Root + "/Prefabs/HeldItems/Consumable/Cigarette.prefab";

        [MenuItem("IRON MAW/Route/Setup Leg Conditions")]
        public static void Setup()
        {
            LegConditionSettingsSO settings = EnsureSettings();
            var rules = AssetDatabase.LoadAssetAtPath<LegRulesSO>(LegRulesPath);
            if (rules != null && rules.Conditions != settings)
            {
                rules.EditorSetConditions(settings);
                EditorUtility.SetDirty(rules);
            }
            else if (rules == null) Debug.LogError($"[{nameof(LegConditionSetupBuilder)}] {LegRulesPath} is missing.");

            SmokePuffProfileSO breath = SmokePuffProfileAssets.EnsureBreath();
            StarfallFx fx = EnsureFxPrefab();
            RunSystemsBuilder.Edit(root => SetupRunSystems(RunSystemsBuilder.Area(root, RunSystemsBuilder.Route), breath, fx));
            WireCigaretteSmoke();
            AssetDatabase.SaveAssets();
            Debug.Log($"[{nameof(LegConditionSetupBuilder)}] Leg conditions set up: {settings.Count} conditions.");
        }

        public static void SetupRunSystems(GameObject route, SmokePuffProfileSO breath, StarfallFx fx)
        {
            if (!route.TryGetComponent(out LegConditionDirector _)) route.AddComponent<LegConditionDirector>();
            LegConditionEnvironment env = route.TryGetComponent(out LegConditionEnvironment e) ? e : route.AddComponent<LegConditionEnvironment>();
            env.EditorSetup(breath);
            EditorUtility.SetDirty(env);
            StarfallDirector starfall = route.TryGetComponent(out StarfallDirector s) ? s : route.AddComponent<StarfallDirector>();
            starfall.EditorSetup(fx);
            EditorUtility.SetDirty(starfall);
        }

        // ─── Conditions ──────────────────────────────────────────────────────────

        private static LegConditionSettingsSO EnsureSettings()
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder(Root + "/Settings", "LegConditions");
            var list = new List<LegConditionSO>
            {
                Ensure("Normal", Normal),
                Ensure("Whiteout", Whiteout),
                Ensure("PolarNight", PolarNight),
                Ensure("HardFrost", HardFrost),
                Ensure("Starfall", Starfall),
                Ensure("MatingSeason", MatingSeason),
            };
            var settings = AssetDatabase.LoadAssetAtPath<LegConditionSettingsSO>(SettingsPath);
            if (settings == null)
            {
                settings = ScriptableObject.CreateInstance<LegConditionSettingsSO>();
                AssetDatabase.CreateAsset(settings, SettingsPath);
            }
            // Append only: the index is the network id. Keep the existing order, add what is missing at the end.
            var conditions = settings.Conditions.Where(c => c != null).ToList();
            foreach (LegConditionSO c in list)
                if (!conditions.Contains(c)) conditions.Add(c);
            settings.EditorSetConditions(conditions.ToArray());
            EditorUtility.SetDirty(settings);
            return settings;
        }

        private static LegConditionSO Ensure(string name, System.Action<LegConditionSO> fill)
        {
            string path = $"{Folder}/LegCondition_{name}.asset";
            var c = AssetDatabase.LoadAssetAtPath<LegConditionSO>(path);
            if (c != null) return c;
            c = ScriptableObject.CreateInstance<LegConditionSO>();
            fill(c);
            AssetDatabase.CreateAsset(c, path);
            EditorUtility.SetDirty(c);
            Debug.Log($"[{nameof(LegConditionSetupBuilder)}] Created {path}.");
            return c;
        }

        private static void Normal(LegConditionSO c) =>
            c.EditorSetup("normal", 35f, "NORMAL DEPARTURE",
                "NO DEVIATIONS\nREPORTED ON THE\nLINE.\n\nPROCEED AS\nSCHEDULED.",
                new Color32(236, 226, 200, 255), new Color32(40, 36, 32, 255), 1f, false);

        private static void Whiteout(LegConditionSO c)
        {
            c.EditorSetup("whiteout", 13f, "WHITEOUT",
                "VISIBILITY LOW,\nAIR STILL. SOUND\nDOES NOT CARRY.\n\nMORE REMNANTS\nAFIELD. KEEP THE\nCARRIER CLOSE.",
                new Color32(214, 215, 212, 255), new Color32(78, 80, 84, 255), 0.55f, false);
            c.Effects.PersecutorSpeed = 0.9f;
            c.Effects.FieldLootBonus = 1f;
            c.Effects.HookBandBonus = 0.5f;
            c.Effects.UpgradeChance = 0.35f;
            c.Effects.UpgradeTable = PriceyRemnants();
            LegConditionLook e = c.Environment;
            e.SunIntensity = 1.6f;
            e.Sky = new Color(0.62f, 0.65f, 0.68f, 1f);
            e.FogProfile = EnsureFog("Whiteout", WhiteoutFog);
            e.ExposureEv = 0.35f;
            e.Saturation = -30f;
            e.Contrast = -25f;
            e.SnowDensity = 0f; // dead calm: no snowfall, no wind, no storm howl as the Persecutor nears
            e.StormFloor = 0f;
            e.StormCut = 1f;
            e.SoundLowPassHz = 2000f;
            e.SoundRange = 0.7f;
        }

        private static void PolarNight(LegConditionSO c)
        {
            c.EditorSetup("polarnight", 13f, "POLAR NIGHT",
                "NO DAYLIGHT\nEXPECTED ON THE\nLEG.\n\nCARRY YOUR OWN\nLIGHT.\nYIELD SLIGHTLY\nABOVE STANDARD.",
                new Color32(24, 24, 28, 255), new Color32(226, 226, 220, 255), 1f, false);
            c.Effects.FieldLootBonus = 0.3f;
            c.Effects.HookBandBonus = 0.4f;
            LegConditionLook e = c.Environment;
            e.SunIntensity = 0f;
            e.Sky = new Color(0f, 0f, 0f, 1f);
            e.FogProfile = EnsureFog("PolarNight", PolarNightFog);
            e.Vignette = 0.42f;
        }

        private static void HardFrost(LegConditionSO c)
        {
            c.EditorSetup("hardfrost", 13f, "HARD FROST",
                "TEMPERATURE WELL\nBELOW STANDARD.\nHEAVY SNOWFALL.\n\nHEAVY REMNANTS\nSURFACED. DRESS\nACCORDINGLY.",
                new Color32(244, 247, 250, 255), new Color32(52, 64, 86, 255), 1f, true);
            c.Effects.PersecutorSpeed = 0.9f;
            c.Effects.FieldLootBonus = 0.25f;
            c.Effects.UpgradeChance = 0.3f;
            c.Effects.UpgradeTable = BigRemnants();
            LegConditionLook e = c.Environment;
            e.Temperature = -35f;
            e.Tint = -5f;
            e.Vignette = 0.32f;
            e.VignetteColor = new Color(0.5f, 0.68f, 0.88f, 1f);
            e.SnowDensity = 3.5f;
            e.StormFloor = 0.3f;
            e.BreathVapor = true;
            e.ItemTint = new Color(0.62f, 0.84f, 1f, 0.6f);
        }

        private static void Starfall(LegConditionSO c)
        {
            c.EditorSetup("starfall", 13f, "STARFALL",
                "OBJECTS OF\nUNKNOWN ORIGIN\nEXPECTED TO LAND\nALONG THE LINE.\n\nDO NOT LOOK UP\nFOR LONG.",
                new Color32(188, 164, 228, 255), new Color32(42, 26, 74, 255), 1f, false);
            c.Effects.Starfalls = new Vector2Int(2, 3);
            LegConditionLook e = c.Environment;
            e.SunTint = new Color(0.78f, 0.55f, 1f, 1f);
            e.Sky = new Color(0.16f, 0.09f, 0.3f, 0.8f);
            e.FogProfile = EnsureFog("Starfall", StarfallFog);
            e.Saturation = 10f;
            e.Tint = 12f;
        }

        private static void MatingSeason(LegConditionSO c)
        {
            c.EditorSetup("mating", 12f, "MATING SEASON",
                "LOCAL FAUNA\nNUMEROUS AND\nTERRITORIAL.\n\nPACKS ATTACK\nUNPROVOKED.\nA LOSS SCATTERS\nTHE PACK.\nSTAY ABOARD.",
                new Color32(156, 46, 48, 255), new Color32(250, 228, 214, 255), 1f, false);
            c.Effects.DogsAggressive = true;
            c.Effects.DogHerdSizeBonus = 2;
            c.Effects.DogHerdSpacing = 0.6f;
        }

        /// <summary>The four most valuable Remnants of the field loot tables (whiteout: more of the loot is expensive).</summary>
        private static LandmarkLootEntry[] PriceyRemnants()
        {
            var loot = AssetDatabase.LoadAssetAtPath<FieldLootSO>(FieldLootPath);
            if (loot == null) return System.Array.Empty<LandmarkLootEntry>();
            var remnants = new HashSet<Remnant>();
            foreach (FieldLootBand band in loot.Bands)
                foreach (LandmarkLootEntry e in band.Table ?? System.Array.Empty<LandmarkLootEntry>())
                    if (e.Prefab is Remnant r) remnants.Add(r);
            return remnants.OrderByDescending(BaseMoney).Take(4)
                .Select(r => new LandmarkLootEntry { Prefab = r, Weight = 1f }).ToArray();
        }

        private static int BaseMoney(Remnant r) => new SerializedObject(r).FindProperty("_money").intValue;

        /// <summary>The big heavy Remnants anomalies use (hard frost: more of the loot is heavy).</summary>
        private static LandmarkLootEntry[] BigRemnants()
        {
            var anomalies = AssetDatabase.LoadAssetAtPath<AnomalySettingsSO>(AnomaliesPath);
            if (anomalies == null) return System.Array.Empty<LandmarkLootEntry>();
            return anomalies.Prefabs.Where(p => p.Prefab != null)
                .Select(p => new LandmarkLootEntry { Prefab = p.Prefab, Weight = 1f }).ToArray();
        }

        // ─── Fog profiles ────────────────────────────────────────────────────────

        private static VolumetricFogProfile EnsureFog(string name, System.Action<VolumetricFogProfile> tune)
        {
            string path = $"{FogFolder}/FogProfile_Condition_{name}.asset";
            var profile = AssetDatabase.LoadAssetAtPath<VolumetricFogProfile>(path);
            if (profile != null) return profile;
            if (!AssetDatabase.CopyAsset(StreetFogPath, path))
            {
                Debug.LogError($"[{nameof(LegConditionSetupBuilder)}] Could not copy {StreetFogPath} to {path}.");
                return null;
            }
            profile = AssetDatabase.LoadAssetAtPath<VolumetricFogProfile>(path);
            tune(profile);
            EditorUtility.SetDirty(profile);
            return profile;
        }

        /// <summary>Dense, pale and lit from within: a bright white wall the crew can still walk through.</summary>
        private static void WhiteoutFog(VolumetricFogProfile p)
        {
            p.density = 0.12f;
            p.albedo = new Color(0.8f, 0.82f, 0.84f, 1f);
            p.brightness = 1.4f;
            p.ambientLightMultiplier = 0.6f;
            p.distantFogColor = new Color(0.7f, 0.72f, 0.75f, 1f);
            p.distantFogStartDistance = 10f;
            p.distantFogDistanceDensity = 0.3f;
        }

        /// <summary>Black but thin: lamps and flashlights still glow in it.</summary>
        private static void PolarNightFog(VolumetricFogProfile p)
        {
            p.density = 0.05f;
            p.albedo = new Color(0.05f, 0.055f, 0.07f, 1f);
            p.distantFogColor = new Color(0.01f, 0.012f, 0.016f, 1f);
            p.distantFogStartDistance = 22f;
            p.distantFogDistanceDensity = 0.14f;
        }

        /// <summary>The street fog tinted to the violet sun.</summary>
        private static void StarfallFog(VolumetricFogProfile p)
        {
            p.albedo = new Color(0.17f, 0.11f, 0.3f, 1f);
            p.distantFogColor = new Color(0.17f, 0.1f, 0.32f, 1f);
        }

        // ─── Starfall FX ─────────────────────────────────────────────────────────

        private static StarfallFx EnsureFxPrefab()
        {
            if (!AssetDatabase.IsValidFolder(MaterialFolder)) AssetDatabase.CreateFolder(Root + "/Materials&Textures", "Starfall");
            Material trail = EnsureMaterial(TrailMaterialPath, "IRON MAW/Starfall Trail", m =>
            {
                m.SetColor("_Color", Color.white);
                m.SetFloat("_ProjectRadius", 100f);
            });
            // The wide multi-point core showed the per-pixel-row wobble as dark cross stripes: smooth core, the halo wobbles.
            if (trail != null && trail.GetFloat("_Wobble") != 0f)
            {
                trail.SetFloat("_Wobble", 0f);
                EditorUtility.SetDirty(trail);
            }
            Material column = EnsureMaterial(ColumnMaterialPath, "IRON MAW/Starfall Trail", m =>
            {
                m.SetColor("_Color", new Color(1f, 1f, 1f, 0.85f));
                m.SetFloat("_ProjectRadius", 100f);
                m.SetFloat("_Levels", 3f);
            });
            Material halo = EnsureMaterial(HaloMaterialPath, "IRON MAW/Starfall Trail", m =>
            {
                m.SetColor("_Color", Color.white);
                m.SetFloat("_ProjectRadius", 100f);
                m.SetFloat("_Levels", 3f);
                m.SetFloat("_Wobble", 1f);
            });
            Material crater = EnsureMaterial(CraterMaterialPath, "IRON MAW/Starfall Crater", m => m.SetColor("_Color", Color.white));
            SmokePuffProfileSO smoke = EnsureCraterSmoke();

            var go = new GameObject("StarfallFx");
            try
            {
                LineRenderer haloLine = AddLine(go.transform, "Halo", halo);
                LineRenderer streak = AddLine(go.transform, "Streak", trail);
                LineRenderer columnLine = AddLine(go.transform, "Column", column);
                var craterGo = new GameObject("Crater");
                craterGo.transform.SetParent(go.transform, false);
                MeshFilter filter = craterGo.AddComponent<MeshFilter>();
                var renderer = craterGo.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = crater;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                var fx = go.AddComponent<StarfallFx>();
                fx.EditorSetup(streak, haloLine, columnLine, filter, smoke);
                if (!AssetDatabase.IsValidFolder(Root + "/Prefabs/Route")) AssetDatabase.CreateFolder(Root + "/Prefabs", "Route");
                GameObject saved = PrefabUtility.SaveAsPrefabAsset(go, FxPrefabPath);
                return saved.GetComponent<StarfallFx>();
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        private static LineRenderer AddLine(Transform parent, string name, Material material)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var line = go.AddComponent<LineRenderer>();
            line.sharedMaterial = material;
            line.useWorldSpace = true;
            line.positionCount = 2;
            line.alignment = LineAlignment.View;
            line.textureMode = LineTextureMode.Stretch;
            line.numCapVertices = 0;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.enabled = false;
            return line;
        }

        private static Material EnsureMaterial(string path, string shaderName, System.Action<Material> init)
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material != null) return material;
            Shader shader = Shader.Find(shaderName);
            if (shader == null)
            {
                Debug.LogError($"[{nameof(LegConditionSetupBuilder)}] Shader {shaderName} not found.");
                return null;
            }
            material = new Material(shader) { name = System.IO.Path.GetFileNameWithoutExtension(path) };
            init(material);
            AssetDatabase.CreateAsset(material, path);
            return material;
        }

        private static SmokePuffProfileSO EnsureCraterSmoke()
        {
            var profile = AssetDatabase.LoadAssetAtPath<SmokePuffProfileSO>(CraterSmokePath);
            bool created = profile == null;
            SmokePuffProfileSO cigarette = SmokePuffProfileAssets.EnsureCigarette();
            if (created) profile = ScriptableObject.CreateInstance<SmokePuffProfileSO>();
            // A thick dark violet thread from the fused snow: bigger, slower, longer lived than tobacco.
            profile.EditorSetup(cigarette.Material, new Vector2(0.03f, 0.06f), 8f,
                new Color(0.2f, 0.12f, 0.3f, 0.8f), new Color(0.34f, 0.28f, 0.44f, 0.8f), -0.06f, 0.8f,
                0, Vector2.one, 0f, Vector2.one, 1f, 1500);
            if (created) AssetDatabase.CreateAsset(profile, CraterSmokePath);
            else EditorUtility.SetDirty(profile);
            var so = new SerializedObject(profile);
            so.FindProperty("_streamLifetime").vector2Value = new Vector2(8f, 14f);
            so.FindProperty("_streamKick").vector2Value = new Vector2(0.6f, 1.4f);
            so.FindProperty("_screenPixels").vector2Value = new Vector2(1f, 10f);
            so.ApplyModifiedPropertiesWithoutUndo();
            return profile;
        }

        // ─── Cigarette ───────────────────────────────────────────────────────────

        /// <summary>The cigarette's smoke now reads its look from the shared profile (set only when empty).</summary>
        private static void WireCigaretteSmoke()
        {
            GameObject root = PrefabUtility.LoadPrefabContents(CigarettePrefabPath);
            try
            {
                if (!root.TryGetComponent(out CigaretteSmokeFx smoke)) return;
                var so = new SerializedObject(smoke);
                SerializedProperty profile = so.FindProperty("_profile");
                if (profile.objectReferenceValue != null) return;
                profile.objectReferenceValue = SmokePuffProfileAssets.EnsureCigarette();
                so.ApplyModifiedPropertiesWithoutUndo();
                PrefabUtility.SaveAsPrefabAsset(root, CigarettePrefabPath);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }
    }
}
