using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace Avgurenok.Editor
{
    /// <summary>
    /// 🗜 Mass model import tool: sets Mesh Compression = High or Medium on every model under Assets/
    /// (or only on the selected ones) and reverts it back. Medium is the project default: High
    /// quantises normals hard enough to visibly break lighting and shadows.
    ///
    /// Why: smaller .data for the web build, plus the quantised vertex positions add a bit of
    /// extra PSX wobble for free. Note that Mesh Compression shrinks the build / download only —
    /// meshes are decompressed on load, runtime vertex memory is governed by Player Settings >
    /// Vertex Compression.
    ///
    /// Revert is exact: before a model is first changed by this tool, its original setting is recorded
    /// in <see cref="BackupPath"/> (tracked in git), and revert restores that value. Models with no
    /// backup entry fall back to Off (Unity default).
    ///
    /// Speed: same trick as <see cref="TextureFilterMassEditor"/> — one StartAssetEditing/StopAssetEditing
    /// bracket, so the whole set reimports once, in parallel; already-matching models are skipped.
    /// </summary>
    internal static class MeshCompressionMassEditor
    {
        private const string MenuRoot = "IRON MAW/Asset Pipeline/Models/";

        private const string BackupPath = "Assets/_AlexAvgurenok/Scripts/Editor/AssetPipeline/MeshCompressionBackup.json";

        /// <summary>Paths containing any of these fragments are never touched by the "all" commands.</summary>
        private static readonly string[] ExcludedPathFragments =
        {
            "/Editor Default Resources/",
            "/Gizmos/",
        };

        [MenuItem(MenuRoot + "Mesh Compression High - All Models", false, 100)]
        private static void ApplyHighAll() => ApplyAll(ModelImporterMeshCompression.High);

        [MenuItem(MenuRoot + "Mesh Compression High - Selected Models", false, 101)]
        private static void ApplyHighSelected() => ApplySelected(ModelImporterMeshCompression.High);

        [MenuItem(MenuRoot + "Mesh Compression Medium - All Models", false, 110)]
        private static void ApplyMediumAll() => ApplyAll(ModelImporterMeshCompression.Medium);

        [MenuItem(MenuRoot + "Mesh Compression Medium - Selected Models", false, 111)]
        private static void ApplyMediumSelected() => ApplySelected(ModelImporterMeshCompression.Medium);

        [MenuItem(MenuRoot + "Mesh Compression High - Selected Models", true)]
        [MenuItem(MenuRoot + "Mesh Compression Medium - Selected Models", true)]
        [MenuItem(MenuRoot + "Revert Mesh Compression - Selected Models", true)]
        private static bool ValidateSelected() => Selection.objects.Length > 0;

        [MenuItem(MenuRoot + "Revert Mesh Compression - All Models", false, 120)]
        private static void RevertAll()
        {
            if (!Confirm("Revert Mesh Compression", "Every model under Assets/ will get its original Mesh Compression back (Off when unknown)."))
                return;

            Run(FindAllModelPaths(), null, "Mesh compression revert (all)");
        }

        [MenuItem(MenuRoot + "Revert Mesh Compression - Selected Models", false, 121)]
        private static void RevertSelected()
        {
            Run(FindSelectedModelPaths(), null, "Mesh compression revert (selected)");
        }

        private static void ApplyAll(ModelImporterMeshCompression target)
        {
            if (!Confirm($"Mesh Compression {target}", $"Every model under Assets/ will get Mesh Compression = {target}."))
                return;

            Run(FindAllModelPaths(), target, $"Mesh compression {target} (all)");
        }

        private static void ApplySelected(ModelImporterMeshCompression target)
        {
            Run(FindSelectedModelPaths(), target, $"Mesh compression {target} (selected)");
        }

        /// <summary>
        /// Headless entry point, no confirmation dialog:
        /// Unity.exe -batchMode -quit -projectPath &lt;project&gt; -executeMethod Avgurenok.Editor.MeshCompressionMassEditor.BatchApplyMediumAll
        /// </summary>
        public static void BatchApplyMediumAll()
        {
            Run(FindAllModelPaths(), ModelImporterMeshCompression.Medium, "Mesh compression Medium (batch)");
        }

        /// <summary>Headless High counterpart of <see cref="BatchApplyMediumAll"/>.</summary>
        public static void BatchApplyHighAll()
        {
            Run(FindAllModelPaths(), ModelImporterMeshCompression.High, "Mesh compression High (batch)");
        }

        /// <summary>Headless counterpart of <see cref="RevertAll"/>.</summary>
        public static void BatchRevertAll()
        {
            Run(FindAllModelPaths(), null, "Mesh compression revert (batch)");
        }

        private static bool Confirm(string title, string what)
        {
            return EditorUtility.DisplayDialog(
                title,
                what + "\n\nUnity will reimport the affected models in one batch - this can take a while.\n\nContinue?",
                "Do it", "Cancel");
        }

        private static List<string> FindAllModelPaths()
        {
            var paths = new List<string>();

            foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { "Assets" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (!IsExcludedPath(path))
                    paths.Add(path);
            }

            return paths;
        }

        /// <summary>
        /// Selected model files, models inside selected folders, and the source model files of meshes
        /// used by selected scene objects / prefabs (MeshFilter, SkinnedMeshRenderer, children included).
        /// </summary>
        private static List<string> FindSelectedModelPaths()
        {
            var paths = new HashSet<string>();

            foreach (var obj in Selection.GetFiltered<Object>(SelectionMode.DeepAssets))
                AddIfModel(AssetDatabase.GetAssetPath(obj), paths);

            foreach (var go in Selection.gameObjects)
            {
                foreach (var filter in go.GetComponentsInChildren<MeshFilter>(true))
                    AddIfModel(AssetDatabase.GetAssetPath(filter.sharedMesh), paths);

                foreach (var skinned in go.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    AddIfModel(AssetDatabase.GetAssetPath(skinned.sharedMesh), paths);
            }

            return new List<string>(paths);
        }

        private static void AddIfModel(string path, HashSet<string> paths)
        {
            if (!string.IsNullOrEmpty(path) && AssetImporter.GetAtPath(path) is ModelImporter)
                paths.Add(path);
        }

        /// <param name="target">Compression to apply; null reverts to the recorded original.</param>
        private static void Run(List<string> paths, ModelImporterMeshCompression? target, string label)
        {
            var stopwatch = Stopwatch.StartNew();
            var backup = LoadBackup();

            var changed = new List<string>();
            int alreadyCorrect = 0;
            int notModel = 0;
            bool cancelled = false;

            int originalWorkerCount = AssetDatabase.DesiredWorkerCount;

            try
            {
                AssetDatabase.DesiredWorkerCount = Mathf.Max(originalWorkerCount, Mathf.Max(1, SystemInfo.processorCount - 2));
                AssetDatabase.ForceToDesiredWorkerCount();
                AssetDatabase.StartAssetEditing();

                for (int i = 0; i < paths.Count; i++)
                {
                    if ((i & 31) == 0 &&
                        EditorUtility.DisplayCancelableProgressBar(label, $"Scanning models... {i}/{paths.Count}", (float)i / paths.Count))
                    {
                        cancelled = true;
                        break;
                    }

                    var path = paths[i];

                    if (AssetImporter.GetAtPath(path) is not ModelImporter importer)
                    {
                        notModel++;
                        continue;
                    }

                    var guid = AssetDatabase.AssetPathToGUID(path);
                    ModelImporterMeshCompression desired;

                    if (target == null)
                    {
                        desired = backup.TryGetValue(guid, out var original) ? original : ModelImporterMeshCompression.Off;
                        backup.Remove(guid);
                    }
                    else
                    {
                        desired = target.Value;

                        // Record the pre-tool value once; later applies (High -> Medium etc.) must not overwrite it.
                        if (importer.meshCompression != desired && !backup.ContainsKey(guid))
                            backup[guid] = importer.meshCompression;
                    }

                    if (importer.meshCompression == desired)
                    {
                        alreadyCorrect++;
                        continue;
                    }

                    importer.meshCompression = desired;
                    AssetDatabase.WriteImportSettingsIfDirty(path);
                    changed.Add(path);
                }
            }
            finally
            {
                SaveBackup(backup);

                EditorUtility.DisplayProgressBar(label, $"Reimporting {changed.Count} models...", 1f);
                AssetDatabase.StopAssetEditing();   // queued reimports happen here, in parallel
                AssetDatabase.Refresh();
                AssetDatabase.DesiredWorkerCount = originalWorkerCount;

                EditorUtility.ClearProgressBar();
            }

            Report(label, stopwatch, paths.Count, changed, alreadyCorrect, notModel, cancelled);
        }

        private static bool IsExcludedPath(string path)
        {
            foreach (var fragment in ExcludedPathFragments)
            {
                if (path.Contains(fragment, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        // ---------- backup of original settings (guid -> original compression) ----------

        [Serializable]
        private class BackupEntry
        {
            public string guid;
            public string path;   // informational only, guid is the key
            public ModelImporterMeshCompression original;
        }

        [Serializable]
        private class BackupFile
        {
            public List<BackupEntry> entries = new();
        }

        private static Dictionary<string, ModelImporterMeshCompression> LoadBackup()
        {
            var result = new Dictionary<string, ModelImporterMeshCompression>();

            if (!File.Exists(BackupPath))
                return result;

            var file = JsonUtility.FromJson<BackupFile>(File.ReadAllText(BackupPath));
            if (file?.entries == null)
                return result;

            foreach (var entry in file.entries)
                result[entry.guid] = entry.original;

            return result;
        }

        private static void SaveBackup(Dictionary<string, ModelImporterMeshCompression> backup)
        {
            if (backup.Count == 0)
            {
                if (File.Exists(BackupPath))
                    AssetDatabase.DeleteAsset(BackupPath);

                return;
            }

            var file = new BackupFile();
            foreach (var pair in backup)
                file.entries.Add(new BackupEntry { guid = pair.Key, path = AssetDatabase.GUIDToAssetPath(pair.Key), original = pair.Value });

            file.entries.Sort((a, b) => string.CompareOrdinal(a.path, b.path));

            File.WriteAllText(BackupPath, JsonUtility.ToJson(file, true));
            AssetDatabase.ImportAsset(BackupPath);
        }

        private static void Report(string label, Stopwatch stopwatch, int scanned, List<string> changed,
            int alreadyCorrect, int notModel, bool cancelled)
        {
            stopwatch.Stop();

            var summary = $"[{label}] changed {changed.Count} of {scanned} models " +
                          $"in {stopwatch.Elapsed.TotalSeconds:0.0}s " +
                          $"(already correct: {alreadyCorrect}, not a model importer: {notModel})" +
                          (cancelled ? "  <- CANCELLED BY USER" : string.Empty);

            if (changed.Count > 0)
            {
                var sample = new System.Text.StringBuilder(summary);
                sample.Append("\nFirst ").Append(Mathf.Min(25, changed.Count)).Append(':');

                for (int i = 0; i < changed.Count && i < 25; i++)
                    sample.Append('\n').Append(changed[i]);

                Debug.Log(sample.ToString());
            }
            else
            {
                Debug.Log(summary + "\nNothing to do - the models already match the target settings.");
            }
        }
    }
}
