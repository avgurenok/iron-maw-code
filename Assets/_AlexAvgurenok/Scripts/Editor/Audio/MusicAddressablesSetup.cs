using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avgurenok.API;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;

namespace Avgurenok.Editor.Audio
{
    /// <summary>
    /// Builder for the Addressable Music Pool: every clip in Audio/Music/Gameready goes to the "Music" group
    /// (one LZ4 bundle per track, local path = StreamingAssets/aa, built with the player), AudioLibrary._musicTracks
    /// lists them, and the WebGL import loads them CompressedInMemory (Streaming is unsupported on Web).
    /// Rerun after adding or removing a track; idempotent.
    /// </summary>
    public static class MusicAddressablesSetup
    {
        public const string MusicFolder = "Assets/_AlexAvgurenok/Audio/Music/Gameready";
        private const string SettingsFolder = "Assets/_AlexAvgurenok/Settings/Addressables";
        private const string LibraryPath = "Assets/_AlexAvgurenok/Settings/Audio/AudioLibrary.asset";
        private const string GroupName = "Music";

        [MenuItem("IRON MAW/Audio/Setup Music Addressables")]
        public static void RunMenu() => Debug.Log(Run());

        public static string Run()
        {
            AddressableAssetSettings settings = AddressableAssetSettingsDefaultObject.GetSettings(false);
            if (settings == null)
            {
                Directory.CreateDirectory(SettingsFolder);
                settings = AddressableAssetSettings.Create(SettingsFolder, "AddressableAssetSettings", true, true);
                AddressableAssetSettingsDefaultObject.Settings = settings;
            }
            // Without this a player build ships a stale (or no) catalog and every track load fails.
            settings.BuildAddressablesWithPlayerBuild = AddressableAssetSettings.PlayerBuildOption.BuildWithPlayer;

            AddressableAssetGroup group = settings.FindGroup(GroupName)
                ?? settings.CreateGroup(GroupName, false, false, true, null, typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema));
            var schema = group.GetSchema<BundledAssetGroupSchema>() ?? group.AddSchema<BundledAssetGroupSchema>();
            schema.IncludeInBuild = true;
            schema.BundleMode = BundledAssetGroupSchema.BundlePackingMode.PackSeparately;
            schema.Compression = BundledAssetGroupSchema.BundleCompressionMode.LZ4; // LZMA is unavailable on Web
            if (!schema.BuildPath.SetVariableByName(settings, AddressableAssetSettings.kLocalBuildPath) ||
                !schema.LoadPath.SetVariableByName(settings, AddressableAssetSettings.kLocalLoadPath))
                return "FAIL could not point the Music group at the Local build/load paths (profile variables missing?)";
            EditorUtility.SetDirty(schema);

            var guids = AssetDatabase.FindAssets("t:AudioClip", new[] { MusicFolder })
                .OrderBy(AssetDatabase.GUIDToAssetPath, System.StringComparer.Ordinal).ToList();
            var keep = new HashSet<string>(guids);
            foreach (var stale in group.entries.Where(e => !keep.Contains(e.guid)).Select(e => e.guid).ToList())
                settings.RemoveAssetEntry(stale);

            var errors = new List<string>();
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                AddressableAssetEntry entry = settings.CreateOrMoveEntry(guid, group);
                entry.address = Path.GetFileNameWithoutExtension(path);
                if (!FixWebImport(path, out string error)) errors.Add(error);
            }

            var library = AssetDatabase.LoadAssetAtPath<AudioLibrarySO>(LibraryPath);
            if (library == null) return $"FAIL no AudioLibrary at {LibraryPath}";
            var so = new SerializedObject(library);
            SerializedProperty list = so.FindProperty("_musicTracks");
            list.arraySize = guids.Count;
            for (int i = 0; i < guids.Count; i++)
            {
                SerializedProperty element = list.GetArrayElementAtIndex(i);
                element.FindPropertyRelative("m_AssetGUID").stringValue = guids[i];
                element.FindPropertyRelative("m_SubObjectName").stringValue = "";
            }
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(library);
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();

            foreach (string e in errors) Debug.LogError("[MusicAddressablesSetup] " + e);
            return $"{(errors.Count == 0 ? "OK" : "PARTIAL")} Music group: {guids.Count} tracks, AudioLibrary pool = {guids.Count}, import errors {errors.Count}";
        }

        // Web: Streaming is unsupported, CompressedInMemory is Unity's advice for background music.
        private static bool FixWebImport(string path, out string error)
        {
            error = null;
            if (AssetImporter.GetAtPath(path) is not AudioImporter importer) { error = $"{path}: no AudioImporter"; return false; }
            if (!importer.ContainsSampleSettingsOverride("WebGL"))
            {
                error = $"{path}: no WebGL override (set it via Audio Import first)";
                return false;
            }
            AudioImporterSampleSettings web = importer.GetOverrideSampleSettings("WebGL");
            if (web.loadType == AudioClipLoadType.CompressedInMemory) return true;
            web.loadType = AudioClipLoadType.CompressedInMemory;
            if (!importer.SetOverrideSampleSettings("WebGL", web))
            {
                error = $"{path}: SetOverrideSampleSettings(WebGL) refused (rate {web.sampleRateOverride})";
                return false;
            }
            importer.SaveAndReimport();
            return true;
        }
    }
}
