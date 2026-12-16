using System.Collections.Generic;
using Unity.Netcode;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Keeps editor-only prefabs out of every NetworkPrefabsList. NGO's NetworkPrefabProcessor adds ANY prefab with a
    /// NetworkObject to DefaultNetworkPrefabs, with no exclusions, so the LocomotiveRigParts donor (Scripts/Editor/...,
    /// a whole trimmed locomotive read only by LocomotiveRigBuilder) shipped in build 4 with its meshes and missing
    /// ProBuilder scripts. Runs after NGO's postprocessor and again before every build.
    /// </summary>
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    internal sealed class NetworkPrefabsListHygiene : AssetPostprocessor, IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;

        // After NetworkPrefabProcessor (default order 0), so an entry it just re-added is removed in the same import.
        public override int GetPostprocessOrder() => 1000;

        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            foreach (string path in imported)
            {
                if (path.EndsWith(".prefab") && IsEditorOnly(path)) { Strip(); return; }
                if (path.EndsWith(".asset") && AssetDatabase.GetMainAssetTypeAtPath(path) == typeof(NetworkPrefabsList)) { Strip(); return; }
            }
        }

        public void OnPreprocessBuild(BuildReport report) => Strip();

        private static bool IsEditorOnly(string path) => path.Contains("/Editor/");

        private static void Strip()
        {
            foreach (string guid in AssetDatabase.FindAssets("t:" + nameof(NetworkPrefabsList)))
            {
                var list = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(AssetDatabase.GUIDToAssetPath(guid));
                if (list == null) continue;

                var junk = new List<NetworkPrefab>();
                foreach (NetworkPrefab entry in list.PrefabList)
                {
                    if (entry?.Prefab == null) continue;
                    string prefabPath = AssetDatabase.GetAssetPath(entry.Prefab);
                    if (IsEditorOnly(prefabPath)) junk.Add(entry);
                }
                if (junk.Count == 0) continue;

                foreach (NetworkPrefab entry in junk)
                {
                    list.Remove(entry);
                    Debug.Log($"[{nameof(NetworkPrefabsListHygiene)}] Removed editor-only '{AssetDatabase.GetAssetPath(entry.Prefab)}' from {list.name}.", list);
                }
                EditorUtility.SetDirty(list);
                AssetDatabase.SaveAssetIfDirty(list);
            }
        }
    }
}
