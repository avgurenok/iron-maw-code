using System.Collections.Generic;
using System.Linq;
using Avgurenok.Gameplay;
using Unity.Netcode;
using UnityEditor;
using UnityEngine;
using UnityEngine.Audio;

namespace Avgurenok.Editor
{
    /// <summary>
    /// IRON MAW/Route/Rebuild Track Blockages: the snow pile prefab (three Winter_pack mountains scaled down, base just
    /// under the lake ice) and the wreck prefab (the landmark CarrierWreck on the rails), both network prefabs with a
    /// TrackBlockage, dig loop and cleared sources; Settings/Route/TrackBlockages.asset (created once, numbers then hand-tuned;
    /// prefabs and loot tables rewritten here) and its link from LegRules.asset. Idempotent. Run Rebuild Landmark Kit first
    /// when the wreck changed (its inside loot points come from there).
    /// </summary>
    public static class TrackBlockageBuilder
    {
        // Remnant odds follow value: weight = (ReferenceMoney / money)^ValueExponent, so every item type contributes the
        // same expected $ share (exponent 1) and pricey ones are rare. Lower the exponent to flatten the curve.
        private const float ReferenceMoney = 80f;
        private const float ValueExponent = 1f;

        private const string Root = "Assets/_AlexAvgurenok/";
        private const string SettingsPath = Root + "Settings/Route/TrackBlockages.asset";
        private const string RulesPath = Root + "Settings/Route/LegRules.asset";
        private const string PrefabFolder = Root + "Prefabs/Route";
        private const string PilePath = PrefabFolder + "/TrackBlockage_SnowPile.prefab";
        private const string WreckPath = PrefabFolder + "/TrackBlockage_Wreck.prefab";
        private const string WreckSource = Root + "Procedural/Landmarks/Prefabs/Landmark_CarrierWreck.prefab";
        private const string LandmarkKitPath = Root + "Settings/Procedural/LandmarkKit.asset";
        private const string LocomotivePath = Root + "Prefabs/Locomotive.prefab";
        private const string NetworkPrefabsPath = "Assets/DefaultNetworkPrefabs.asset";
        private static readonly string[] Mountains =
        {
            Root + "Winter_pack/Prefabs/Background/Mountain_01.prefab",
            Root + "Winter_pack/Prefabs/Background/Mountain_02.prefab",
            Root + "Winter_pack/Prefabs/Background/Mountain_03.prefab",
        };

        // Pile size: footprint across its widest side and height from the base (the base is under the ice).
        private const float PileFootprint = 26f;
        private const float PileHeight = 10.5f;
        // CoastSettings.LakeDepth (2.5) plus a little: no gap at the ice edge.
        private const float PileBaseBelowRails = 2.8f;
        private const int MaxDiggers = 4;

        [MenuItem("IRON MAW/Route/Rebuild Track Blockages")]
        public static void Rebuild()
        {
            if (!AssetDatabase.IsValidFolder(PrefabFolder)) AssetDatabase.CreateFolder(Root + "Prefabs", "Route");

            var settings = AssetDatabase.LoadAssetAtPath<TrackBlockageSO>(SettingsPath);
            if (settings == null)
            {
                settings = ScriptableObject.CreateInstance<TrackBlockageSO>();
                AssetDatabase.CreateAsset(settings, SettingsPath);
            }

            AudioMixerGroup group = FindSfxMixerGroup();
            TrackBlockage pile = BuildPile(settings, group);
            TrackBlockage wreck = BuildWreck(settings, group);
            if (pile == null || wreck == null) return;

            var kit = AssetDatabase.LoadAssetAtPath<LandmarkKitSO>(LandmarkKitPath);
            if (kit == null) Debug.LogError($"[{nameof(TrackBlockageBuilder)}] {LandmarkKitPath} missing: blockages get no loot table.");
            settings.EditorSetup(pile, wreck,
                kit != null ? WeightByValue(kit.Remnants) : System.Array.Empty<LandmarkLootEntry>(),
                kit != null ? kit.Coal.ToArray() : System.Array.Empty<LandmarkLootEntry>());
            EditorUtility.SetDirty(settings);

            var rules = AssetDatabase.LoadAssetAtPath<LegRulesSO>(RulesPath);
            if (rules == null) Debug.LogError($"[{nameof(TrackBlockageBuilder)}] {RulesPath} missing: run IRON MAW/Route/Setup Leg Rules.");
            else if (rules.Blockages != settings)
            {
                rules.EditorSetBlockages(settings);
                EditorUtility.SetDirty(rules);
            }

            Register(pile.gameObject);
            Register(wreck.gameObject);
            AssetDatabase.SaveAssets();
            AssetDatabase.ImportAsset(SettingsPath, ImportAssetOptions.ForceUpdate);
            AssetDatabase.ImportAsset(RulesPath, ImportAssetOptions.ForceUpdate);
            Debug.Log($"[{nameof(TrackBlockageBuilder)}] Track blockages rebuilt: {PilePath}, {WreckPath}, {SettingsPath}.", settings);
        }

        private static TrackBlockage BuildPile(TrackBlockageSO settings, AudioMixerGroup group)
        {
            var root = new GameObject("TrackBlockage_SnowPile");
            try
            {
                root.AddComponent<NetworkObject>();
                var blockage = root.AddComponent<TrackBlockage>();
                Transform visual = Child(root.transform, "Visual");
                var variants = new List<GameObject>();
                for (int i = 0; i < Mountains.Length; i++)
                {
                    var source = AssetDatabase.LoadAssetAtPath<GameObject>(Mountains[i]);
                    if (source == null)
                    {
                        Debug.LogError($"[{nameof(TrackBlockageBuilder)}] Mountain prefab missing: {Mountains[i]}");
                        return null;
                    }
                    var mountain = (GameObject)PrefabUtility.InstantiatePrefab(source, visual);
                    mountain.name = $"Pile_{i}";
                    // Measured at scale 1 at the origin, then scaled: footprint and height fixed, pivot = base center.
                    mountain.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
                    mountain.transform.localScale = Vector3.one;
                    Bounds b = RendererBounds(mountain, visual);
                    float sxz = PileFootprint / Mathf.Max(b.size.x, b.size.z);
                    float sy = PileHeight / b.size.y;
                    mountain.transform.localScale = new Vector3(sxz, sy, sxz);
                    mountain.transform.localPosition = new Vector3(-b.center.x * sxz, -PileBaseBelowRails - b.min.y * sy, -b.center.z * sxz);
                    StaticOff(mountain);
                    variants.Add(mountain);
                }
                (AudioSource[] loops, AudioSource cleared) = AddAudio(root.transform, group);
                blockage.EditorSetup(settings, TrackBlockageKind.SnowPile, visual, variants.ToArray(), loops, cleared);
                return PrefabUtility.SaveAsPrefabAsset(root, PilePath).GetComponent<TrackBlockage>();
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        private static TrackBlockage BuildWreck(TrackBlockageSO settings, AudioMixerGroup group)
        {
            var source = AssetDatabase.LoadAssetAtPath<GameObject>(WreckSource);
            if (source == null)
            {
                Debug.LogError($"[{nameof(TrackBlockageBuilder)}] {WreckSource} missing: run IRON MAW/Railroad/Rebuild Landmark Kit.");
                return null;
            }
            var root = new GameObject("TrackBlockage_Wreck");
            try
            {
                root.AddComponent<NetworkObject>();
                var blockage = root.AddComponent<TrackBlockage>();
                Transform visual = Child(root.transform, "Visual");
                var hull = (GameObject)PrefabUtility.InstantiatePrefab(source, visual);
                hull.name = "Wreck";
                hull.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
                StaticOff(hull);
                (AudioSource[] loops, AudioSource cleared) = AddAudio(root.transform, group);
                blockage.EditorSetup(settings, TrackBlockageKind.Wreck, visual, new[] { hull }, loops, cleared);
                return PrefabUtility.SaveAsPrefabAsset(root, WreckPath).GetComponent<TrackBlockage>();
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        private static Transform Child(Transform parent, string name)
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent, false);
            return t;
        }

        // It moves on removal: never batched or baked as static.
        private static void StaticOff(GameObject go)
        {
            foreach (Transform t in go.GetComponentsInChildren<Transform>(true))
                GameObjectUtility.SetStaticEditorFlags(t.gameObject, 0);
        }

        private static Bounds RendererBounds(GameObject go, Transform space)
        {
            Renderer[] renderers = go.GetComponentsInChildren<Renderer>(true);
            var b = new Bounds();
            bool first = true;
            foreach (Renderer r in renderers)
            {
                if (r is not MeshRenderer || !r.TryGetComponent(out MeshFilter mf) || mf.sharedMesh == null) continue;
                Matrix4x4 m = space.worldToLocalMatrix * r.transform.localToWorldMatrix;
                Bounds mb = mf.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    Vector3 p = m.MultiplyPoint3x4(corner);
                    if (first) { b = new Bounds(p, Vector3.zero); first = false; }
                    else b.Encapsulate(p);
                }
            }
            return b;
        }

        private static (AudioSource[] Loops, AudioSource Cleared) AddAudio(Transform root, AudioMixerGroup group)
        {
            Transform audio = Child(root, "Audio");
            var loops = new AudioSource[MaxDiggers];
            for (int i = 0; i < MaxDiggers; i++) loops[i] = Source(audio, $"DigLoop_{i}", group, loop: true, maxDistance: 40f);
            return (loops, Source(audio, "Cleared", group, loop: false, maxDistance: 120f));
        }

        private static AudioSource Source(Transform parent, string name, AudioMixerGroup group, bool loop, float maxDistance)
        {
            var source = Child(parent, name).gameObject.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.loop = loop;
            source.spatialBlend = 1f;
            source.dopplerLevel = 0f;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.minDistance = 2f;
            source.maxDistance = maxDistance;
            source.outputAudioMixerGroup = group;
            return source;
        }

        /// <summary>The mixer group the cab lever's loops use (same as the harpoon launcher builder).</summary>
        /// <summary>The kit's remnants with odds inverse to their base money (Remnant._money), see ReferenceMoney.</summary>
        private static LandmarkLootEntry[] WeightByValue(IEnumerable<LandmarkLootEntry> table)
        {
            var result = new List<LandmarkLootEntry>();
            foreach (LandmarkLootEntry entry in table)
            {
                LandmarkLootEntry weighted = entry;
                if (entry.Prefab == null) continue;
                SerializedProperty money = new SerializedObject(entry.Prefab).FindProperty("_money");
                if (money == null || money.intValue <= 0)
                {
                    Debug.LogError($"[{nameof(TrackBlockageBuilder)}] {entry.Prefab.name} has no Remnant._money > 0: keeping its kit weight.", entry.Prefab);
                }
                else
                {
                    weighted.Weight = Mathf.Round(Mathf.Pow(ReferenceMoney / money.intValue, ValueExponent) * 100f) / 100f;
                }
                result.Add(weighted);
            }
            return result.ToArray();
        }

        private static AudioMixerGroup FindSfxMixerGroup()
        {
            var locomotive = AssetDatabase.LoadAssetAtPath<GameObject>(LocomotivePath);
            ThrottleLever lever = locomotive != null ? locomotive.GetComponentInChildren<ThrottleLever>(true) : null;
            AudioSource source = lever != null ? new SerializedObject(lever).FindProperty("_creakSource").objectReferenceValue as AudioSource : null;
            if (source == null || source.outputAudioMixerGroup == null)
                Debug.LogWarning($"[{nameof(TrackBlockageBuilder)}] No mixer group on the ThrottleLever creak source; blockage sounds use the default output.");
            return source != null ? source.outputAudioMixerGroup : null;
        }

        private static void Register(GameObject prefab)
        {
            var list = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(NetworkPrefabsPath);
            if (list == null)
            {
                Debug.LogError($"[{nameof(TrackBlockageBuilder)}] {NetworkPrefabsPath} missing; {prefab.name} is not registered.");
                return;
            }
            if (list.PrefabList.Any(p => p.Prefab == prefab)) return;
            list.Add(new NetworkPrefab { Prefab = prefab });
            EditorUtility.SetDirty(list);
        }
    }
}
