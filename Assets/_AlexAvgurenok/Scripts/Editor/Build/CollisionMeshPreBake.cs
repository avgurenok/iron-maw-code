using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Unity 6.7 warns "Pre-baked collision is disabled on N mesh(es) referenced by Mesh Collider components":
    /// the global PlayerSettings.bakeCollisionMeshes is being replaced by a per-mesh flag. This marks every mesh
    /// that a MeshCollider in a build prefab points at (triangle or convex, as the collider uses it), so the
    /// player keeps the cooked collision data and the warning goes away. Runs before each build and from the
    /// menu; idempotent. Builders overwrite generated meshes with CopySerialized, which clears the flag, so the
    /// build pass is what keeps it right.
    /// </summary>
    internal sealed class CollisionMeshPreBake : IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report) => Apply();

        [MenuItem("IRON MAW/Build/Mark Collision Meshes For Pre-Bake")]
        private static void Menu() => Apply();

        private static void Apply()
        {
            var wanted = new Dictionary<Mesh, (bool triangle, bool convex)>();
            foreach (string path in CollectPrefabs())
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab == null) continue;
                foreach (MeshCollider mc in prefab.GetComponentsInChildren<MeshCollider>(true))
                {
                    if (mc.sharedMesh == null) continue;
                    wanted.TryGetValue(mc.sharedMesh, out var v);
                    wanted[mc.sharedMesh] = mc.convex ? (v.triangle, true) : (true, v.convex);
                }
            }

            int changed = 0;
            var models = new Dictionary<ModelImporter, (bool triangle, bool convex)>();
            foreach (var (mesh, use) in wanted)
            {
                string path = AssetDatabase.GetAssetPath(mesh);
                if (string.IsNullOrEmpty(path)) continue; // built-in or scene mesh
                if (AssetImporter.GetAtPath(path) is ModelImporter mi)
                {
                    // The model-level flag covers all its meshes; collect, then reimport each model once.
                    models.TryGetValue(mi, out var m);
                    models[mi] = (m.triangle | use.triangle, m.convex | use.convex);
                    continue;
                }
                bool dirty = false;
                if (use.triangle && !mesh.HasPreBakeCollisionMesh(false)) { mesh.SetPreBakeCollisionMesh(false, true); dirty = true; }
                if (use.convex && !mesh.HasPreBakeCollisionMesh(true)) { mesh.SetPreBakeCollisionMesh(true, true); dirty = true; }
                if (!dirty) continue;
                EditorUtility.SetDirty(mesh);
                changed++;
            }
            foreach (var (mi, use) in models)
            {
                bool dirty = false;
                if (use.triangle && !mi.HasPreBakeCollisionMesh(false)) { mi.SetPreBakeCollisionMesh(false, true); dirty = true; }
                if (use.convex && !mi.HasPreBakeCollisionMesh(true)) { mi.SetPreBakeCollisionMesh(true, true); dirty = true; }
                if (!dirty) continue;
                mi.SaveAndReimport();
                changed++;
            }
            if (changed > 0) AssetDatabase.SaveAssets();
            Debug.Log($"[{nameof(CollisionMeshPreBake)}] {wanted.Count} collider meshes, {changed} assets marked for pre-baked collision.");
        }

        /// <summary>Prefabs reachable from the build scenes, plus every prefab under a Resources folder.</summary>
        private static IEnumerable<string> CollectPrefabs()
        {
            var roots = new List<string>();
            foreach (EditorBuildSettingsScene s in EditorBuildSettings.scenes)
                if (s.enabled) roots.Add(s.path);
            var seen = new HashSet<string>();
            foreach (string dep in AssetDatabase.GetDependencies(roots.ToArray(), true))
                if (dep.EndsWith(".prefab") && seen.Add(dep)) yield return dep;
            foreach (string guid in AssetDatabase.FindAssets("t:Prefab"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.Contains("/Resources/") && seen.Add(path)) yield return path;
            }
        }
    }
}
