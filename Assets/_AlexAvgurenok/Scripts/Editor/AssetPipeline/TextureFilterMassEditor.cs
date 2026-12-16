using System.Collections.Generic;
using System.Diagnostics;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Avgurenok.Editor
{
    /// <summary>
    /// 🎛 Mass texture import tool: flips every texture in Assets/ to Point filtering
    /// (crunchy pixel look) and back to Unity defaults, and keeps the Resize Algorithm
    /// consistent — Bilinear for Normal maps, Mitchell for everything else.
    ///
    /// Speed: settings are written straight to the .meta files inside a single
    /// StartAssetEditing/StopAssetEditing bracket, so the whole project reimports once,
    /// in parallel, instead of once per asset. Textures that already match are skipped,
    /// which makes every re-run nearly instant.
    /// </summary>
    internal static class TextureFilterMassEditor
    {
        private const string MenuRoot = "IRON MAW/Asset Pipeline/Textures/";

        /// <summary>Paths containing any of these fragments are never touched.</summary>
        private static readonly string[] ExcludedPathFragments =
        {
            "/Editor Default Resources/",
            "/Gizmos/",
            "/Plugins/Sirenix/",     // Odin inspector icons — point filtering makes the editor UI ugly
            "/VolumetricFog2/",      // 3D noise / fog masks — point filtering makes fog blocky
        };

        /// <summary>Lower-cased file-name fragments that are never touched.</summary>
        private static readonly string[] ExcludedNameFragments =
        {
            "lut",      // color-grading lookup textures break hard under Point filtering
            "lookup",
        };

        /// <summary>Texture types that must keep smooth filtering to stay correct.</summary>
        private static readonly TextureImporterType[] ExcludedTextureTypes =
        {
            TextureImporterType.Lightmap,
            TextureImporterType.Cookie,
        };

        /// <summary>Platform override tabs whose Resize Algorithm is kept in sync when overridden.</summary>
        private static readonly string[] PlatformNames = { "Standalone", "Android", "iPhone", "WebGL" };

        [MenuItem(MenuRoot + "Apply Point Filter To All Textures", false, 100)]
        private static void ApplyPointFilter()
        {
            if (!Confirm("Point filter", "FilterMode.Point"))
                return;

            Run(FilterMode.Point, applyNormalMapRule: true, dryRun: false, label: "Point filter");
        }

        [MenuItem(MenuRoot + "Revert All Textures To Unity Defaults", false, 101)]
        private static void RevertToDefaults()
        {
            if (!Confirm("Revert to defaults", "FilterMode.Bilinear + Mitchell resize"))
                return;

            Run(FilterMode.Bilinear, applyNormalMapRule: false, dryRun: false, label: "Revert to defaults");
        }

        [MenuItem(MenuRoot + "Dry Run - Report What Point Filter Would Change", false, 120)]
        private static void DryRunPointFilter()
        {
            Run(FilterMode.Point, applyNormalMapRule: true, dryRun: true, label: "Point filter (dry run)");
        }

        /// <summary>
        /// Headless entry point, no confirmation dialog:
        /// Unity.exe -batchMode -quit -projectPath &lt;project&gt; -executeMethod Avgurenok.Editor.TextureFilterMassEditor.BatchApplyPointFilter
        /// </summary>
        public static void BatchApplyPointFilter()
        {
            Run(FilterMode.Point, applyNormalMapRule: true, dryRun: false, label: "Point filter (batch)");
        }

        /// <summary>Headless counterpart of <see cref="RevertToDefaults"/>.</summary>
        public static void BatchRevertToDefaults()
        {
            Run(FilterMode.Bilinear, applyNormalMapRule: false, dryRun: false, label: "Revert to defaults (batch)");
        }

        private static bool Confirm(string title, string what)
        {
            return EditorUtility.DisplayDialog(
                title,
                $"Every texture under Assets/ will be set to {what}.\n\n" +
                "Unity will reimport the affected textures in one batch - this can take a while on the first run.\n\n" +
                "Continue?",
                "Do it", "Cancel");
        }

        private static void Run(FilterMode filter, bool applyNormalMapRule, bool dryRun, string label)
        {
            var stopwatch = Stopwatch.StartNew();
            var guids = AssetDatabase.FindAssets("t:Texture", new[] { "Assets" });

            var changed = new List<string>();
            int alreadyCorrect = 0;
            int excluded = 0;
            int notImportable = 0;
            bool cancelled = false;

            int originalWorkerCount = AssetDatabase.DesiredWorkerCount;
            bool batching = false;

            try
            {
                if (!dryRun)
                {
                    AssetDatabase.DesiredWorkerCount = Mathf.Max(originalWorkerCount, Mathf.Max(1, SystemInfo.processorCount - 2));
                    AssetDatabase.ForceToDesiredWorkerCount();
                    AssetDatabase.StartAssetEditing();
                    batching = true;
                }

                for (int i = 0; i < guids.Length; i++)
                {
                    if ((i & 63) == 0 &&
                        EditorUtility.DisplayCancelableProgressBar(label, $"Scanning textures... {i}/{guids.Length}", (float)i / guids.Length))
                    {
                        cancelled = true;
                        break;
                    }

                    var path = AssetDatabase.GUIDToAssetPath(guids[i]);

                    if (IsExcludedPath(path))
                    {
                        excluded++;
                        continue;
                    }

                    if (AssetImporter.GetAtPath(path) is not TextureImporter importer)
                    {
                        notImportable++; // render textures, font atlases and other non-file-backed textures
                        continue;
                    }

                    if (IsExcludedType(importer.textureType))
                    {
                        excluded++;
                        continue;
                    }

                    if (ApplyTo(importer, filter, DesiredAlgorithm(importer, applyNormalMapRule), dryRun))
                    {
                        if (!dryRun)
                            AssetDatabase.WriteImportSettingsIfDirty(path);

                        changed.Add(path);
                    }
                    else
                    {
                        alreadyCorrect++;
                    }
                }
            }
            finally
            {
                if (batching)
                {
                    EditorUtility.DisplayProgressBar(label, $"Reimporting {changed.Count} textures...", 1f);
                    AssetDatabase.StopAssetEditing();   // queued reimports happen here, in parallel
                    AssetDatabase.Refresh();
                    AssetDatabase.DesiredWorkerCount = originalWorkerCount;
                }

                EditorUtility.ClearProgressBar();
            }

            Report(label, stopwatch, guids.Length, changed, alreadyCorrect, excluded, notImportable, dryRun, cancelled);
        }

        /// <summary>Normal maps resize with Bilinear, everything else with Mitchell.</summary>
        private static TextureResizeAlgorithm DesiredAlgorithm(TextureImporter importer, bool applyNormalMapRule)
        {
            if (!applyNormalMapRule)
                return TextureResizeAlgorithm.Mitchell;

            return importer.textureType == TextureImporterType.NormalMap
                ? TextureResizeAlgorithm.Bilinear
                : TextureResizeAlgorithm.Mitchell;
        }

        /// <summary>Returns true when the importer needed a change (and got one, unless this is a dry run).</summary>
        private static bool ApplyTo(TextureImporter importer, FilterMode filter, TextureResizeAlgorithm algorithm, bool dryRun)
        {
            bool dirty = false;

            if (importer.filterMode != filter)
            {
                if (!dryRun)
                    importer.filterMode = filter;

                dirty = true;
            }

            var defaults = importer.GetDefaultPlatformTextureSettings();
            if (defaults.resizeAlgorithm != algorithm)
            {
                defaults.resizeAlgorithm = algorithm;

                if (!dryRun)
                    importer.SetPlatformTextureSettings(defaults);

                dirty = true;
            }

            foreach (var platform in PlatformNames)
            {
                TextureImporterPlatformSettings settings;

                try
                {
                    settings = importer.GetPlatformTextureSettings(platform);
                }
                catch
                {
                    continue; // platform module not installed
                }

                if (settings == null || !settings.overridden || settings.resizeAlgorithm == algorithm)
                    continue;

                settings.resizeAlgorithm = algorithm;

                if (!dryRun)
                    importer.SetPlatformTextureSettings(settings);

                dirty = true;
            }

            return dirty;
        }

        private static bool IsExcludedPath(string path)
        {
            foreach (var fragment in ExcludedPathFragments)
            {
                if (path.Contains(fragment, System.StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            var fileName = System.IO.Path.GetFileNameWithoutExtension(path);

            foreach (var fragment in ExcludedNameFragments)
            {
                if (fileName.Contains(fragment, System.StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static bool IsExcludedType(TextureImporterType type)
        {
            foreach (var excludedType in ExcludedTextureTypes)
            {
                if (type == excludedType)
                    return true;
            }

            return false;
        }

        private static void Report(string label, Stopwatch stopwatch, int scanned, List<string> changed,
            int alreadyCorrect, int excluded, int notImportable, bool dryRun, bool cancelled)
        {
            stopwatch.Stop();

            var summary = $"[{label}] {(dryRun ? "would change" : "changed")} {changed.Count} of {scanned} textures " +
                          $"in {stopwatch.Elapsed.TotalSeconds:0.0}s " +
                          $"(already correct: {alreadyCorrect}, skipped by filter: {excluded}, not file-backed: {notImportable})" +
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
                Debug.Log(summary + "\nNothing to do - the project already matches the target settings.");
            }
        }
    }
}
