using System.Linq;
using Avgurenok.Gameplay;
using Unity.Netcode;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Assembles Persecutor gameplay on Persecutor.prefab in one click and registers it
/// in the locomotive StationDirector. Idempotent: re-export the model and rebuild.
///
///   1. Root: NetworkObject + PersecutorMonster (server: timetable, mood, intro) +
///      PersecutorBody (stop-motion pose) + VoidHorizon (pull center is the Void bone) +
///      PersecutorFeeding (meat and bodies pulled in and eaten buy sleep; feast FX).
///   2. Prefab added to DefaultNetworkPrefabs (server spawns it on every leg).
///   3. Locomotive.prefab: TrainDevourMotion (shake in the hug, flight into the Void); RunSystems StationDirector
///      gets the monster prefab (arrival numbers are tuned on the prefab, not here); TrainArrivalTimer
///      has no lateness penalty: the monster punishes lateness, the timer only rewards early arrival.
/// </summary>
public static class PersecutorPrefabBuilder
{
    private const string PrefabPath = "Assets/_AlexAvgurenok/Prefabs/Monsters/Persecutor.prefab";
    private const string LocomotivePath = "Assets/_AlexAvgurenok/Prefabs/Locomotive.prefab";
    private const string NetworkPrefabsPath = "Assets/DefaultNetworkPrefabs.asset";

    [MenuItem("IRON MAW/Monsters/Setup Persecutor")]
    private static void Menu() => Debug.Log(Build());

    public static string Build()
    {
        var log = new System.Text.StringBuilder();

        GameObject root = PrefabUtility.LoadPrefabContents(PrefabPath);
        try
        {
            GetOrAdd<NetworkObject>(root);
            var monster = GetOrAdd<PersecutorMonster>(root);
            GetOrAdd<PersecutorBody>(root);
            var horizon = GetOrAdd<VoidHorizon>(root);
            GetOrAdd<PersecutorFeeding>(root);

            var horizonSo = new SerializedObject(horizon);
            horizonSo.FindProperty("_center").objectReferenceValue = FindDeep(root.transform, "Void");
            horizonSo.FindProperty("_monster").objectReferenceValue = monster;
            horizonSo.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
            log.Append("prefab saved; ");
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }

        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        RegisterNetworkPrefab(prefab, log);
        WireLocomotive(prefab.GetComponent<PersecutorMonster>(), log);

        AssetDatabase.SaveAssets();
        return "[PersecutorPrefabBuilder] " + log;
    }

    private static void WireLocomotive(PersecutorMonster monster, System.Text.StringBuilder log)
    {
        RunSystemsBuilder.Edit(run =>
        {
            var director = run.GetComponentInChildren<StationDirector>(true);
            if (director == null)
            {
                log.Append("NO StationDirector on RunSystems; ");
                return;
            }

            var so = new SerializedObject(director);
            so.FindProperty("_persecutorPrefab").objectReferenceValue = monster;
            // Arrival tuning (_arrivalTriggerDistance) lives on RunSystems.prefab now; this used to clobber it with 40.
            so.ApplyModifiedPropertiesWithoutUndo();

            var timer = run.GetComponentInChildren<TrainArrivalTimer>(true);
            if (timer != null)
            {
                var timerSo = new SerializedObject(timer);
                timerSo.FindProperty("_maxLatePenalty").floatValue = 0f;
                timerSo.ApplyModifiedPropertiesWithoutUndo();
            }
            log.Append("RunSystems wired (persecutor, no late penalty); ");
        });

        GameObject loco = PrefabUtility.LoadPrefabContents(LocomotivePath);
        try
        {
            var devour = GetOrAdd<TrainDevourMotion>(loco);
            var devourSo = new SerializedObject(devour);
            devourSo.FindProperty("_shakeTarget").objectReferenceValue = loco.transform.Find("Cowcatcher/Body_Pivot");
            devourSo.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(loco, LocomotivePath);
            log.Append("Locomotive wired (devour motion); ");
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(loco);
        }
    }

    private static void RegisterNetworkPrefab(GameObject prefab, System.Text.StringBuilder log)
    {
        var list = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(NetworkPrefabsPath);
        if (list == null || prefab == null) return;
        if (list.PrefabList.Any(p => p.Prefab == prefab)) return;

        list.Add(new NetworkPrefab { Prefab = prefab });
        EditorUtility.SetDirty(list);
        log.Append("registered in DefaultNetworkPrefabs; ");
    }

    private static T GetOrAdd<T>(GameObject go) where T : Component =>
        go.TryGetComponent(out T existing) ? existing : go.AddComponent<T>();

    private static Transform FindDeep(Transform root, string name)
    {
        if (root.name == name) return root;
        foreach (Transform child in root)
        {
            Transform found = FindDeep(child, name);
            if (found != null) return found;
        }
        return null;
    }
}
