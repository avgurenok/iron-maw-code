using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avgurenok.API;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.Build;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Avgurenok.Editor.Audio
{
    /// <summary>
    /// Generates the runtime sound banks from AudioLibrary (the authoring source the Sound Catalog edits):
    /// <list type="bullet">
    /// <item>Menu bank (AudioManager, Persistent, ships in .data): every UI clip, legacy music clips, the Music Pool
    /// references, and every SFX whose clip the build ships in .data anyway (bound to a UISoundType too, or referenced
    /// directly by a build scene, prefab, preloaded asset or Resources).</item>
    /// <item>Game SFX bank (Addressable group "GameSfx", one LZ4 bundle, Local paths, built with the player):
    /// every other SFX clip. Downloaded at boot; the host waits for it on every machine before loading Game.</item>
    /// </list>
    /// No clip is in both: the split is by clip, decided from what the build reaches without the banks.
    /// Reruns automatically when AudioLibrary changes and before every player build (before Addressables builds).
    /// </summary>
    public static class AudioBanksBuilder
    {
        public const string LibraryPath = "Assets/_AlexAvgurenok/Settings/Audio/AudioLibrary.asset";
        public const string MenuBankPath = "Assets/_AlexAvgurenok/Settings/Audio/AudioMenuBank.asset";
        public const string GameBankPath = "Assets/_AlexAvgurenok/Settings/Audio/AudioGameSfxBank.asset";
        private const string GroupName = "GameSfx";
        private const string GameBankAddress = "GameSfxBank";

        [MenuItem("IRON MAW/Audio/Rebuild Audio Banks")]
        public static void RunMenu() => Debug.Log(Run());

        /// <summary>Returns "OK ..." or "FAIL ...". Writes assets only when their content changes.</summary>
        public static string Run()
        {
            var watch = Stopwatch.StartNew();
            var library = AssetDatabase.LoadAssetAtPath<AudioLibrarySO>(LibraryPath);
            if (library == null) return $"FAIL no AudioLibrary at {LibraryPath}";

            AudioBankSO menuBank = LoadOrCreate(MenuBankPath);
            AudioBankSO gameBank = LoadOrCreate(GameBankPath);

            AddressableAssetSettings settings = AddressableAssetSettingsDefaultObject.GetSettings(false);
            if (settings == null) return "FAIL no Addressable settings (run IRON MAW/Audio/Setup Music Addressables first)";

            var skip = new HashSet<string>(StringComparer.Ordinal) { LibraryPath, MenuBankPath, GameBankPath };
            HashSet<string> shipped = CollectShippedClips(skip, out string libraryReachedFrom);
            if (libraryReachedFrom != null)
                return $"FAIL AudioLibrary is referenced by {libraryReachedFrom} in the build: it would pull every SFX clip into .data. " +
                       "Reference the generated AudioMenuBank instead.";

            var libSo = new SerializedObject(library);
            var ui = ReadEntries(libSo.FindProperty("_uiClips"));
            var music = ReadEntries(libSo.FindProperty("_musicClips"));
            var sfx = ReadEntries(libSo.FindProperty("_sfxClips"));

            // UI and legacy music clips ship in .data through the menu bank, so an SFX sharing one stays there too.
            foreach (var (_, clip) in ui) shipped.Add(AssetDatabase.GetAssetPath(clip));
            foreach (var (_, clip) in music) shipped.Add(AssetDatabase.GetAssetPath(clip));

            var menuSfx = new List<(int, AudioClip)>();
            var gameSfx = new List<(int, AudioClip)>();
            foreach (var entry in sfx)
                (shipped.Contains(AssetDatabase.GetAssetPath(entry.Item2)) ? menuSfx : gameSfx).Add(entry);

            // Game bank asset: Addressable, alone in its group (its clips follow it into the one bundle).
            AddressableAssetGroup group = settings.FindGroup(GroupName)
                ?? settings.CreateGroup(GroupName, false, false, true, null, typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema));
            var schema = group.GetSchema<BundledAssetGroupSchema>() ?? group.AddSchema<BundledAssetGroupSchema>();
            bool schemaChanged = false;
            if (!schema.IncludeInBuild) { schema.IncludeInBuild = true; schemaChanged = true; }
            if (schema.BundleMode != BundledAssetGroupSchema.BundlePackingMode.PackTogether)
            { schema.BundleMode = BundledAssetGroupSchema.BundlePackingMode.PackTogether; schemaChanged = true; }
            if (schema.Compression != BundledAssetGroupSchema.BundleCompressionMode.LZ4)
            { schema.Compression = BundledAssetGroupSchema.BundleCompressionMode.LZ4; schemaChanged = true; } // LZMA is unavailable on Web
            if (schema.BuildPath.GetName(settings) != AddressableAssetSettings.kLocalBuildPath ||
                schema.LoadPath.GetName(settings) != AddressableAssetSettings.kLocalLoadPath)
            {
                if (!schema.BuildPath.SetVariableByName(settings, AddressableAssetSettings.kLocalBuildPath) ||
                    !schema.LoadPath.SetVariableByName(settings, AddressableAssetSettings.kLocalLoadPath))
                    return "FAIL could not point the GameSfx group at the Local build/load paths";
                schemaChanged = true;
            }
            if (schemaChanged) EditorUtility.SetDirty(schema);
            if (settings.BuildAddressablesWithPlayerBuild != AddressableAssetSettings.PlayerBuildOption.BuildWithPlayer)
            {
                settings.BuildAddressablesWithPlayerBuild = AddressableAssetSettings.PlayerBuildOption.BuildWithPlayer;
                EditorUtility.SetDirty(settings);
            }

            string gameGuid = AssetDatabase.AssetPathToGUID(GameBankPath);
            AddressableAssetEntry gameEntry = settings.FindAssetEntry(gameGuid);
            if (gameEntry == null || gameEntry.parentGroup != group) gameEntry = settings.CreateOrMoveEntry(gameGuid, group);
            if (gameEntry.address != GameBankAddress) gameEntry.address = GameBankAddress;
            foreach (var stale in group.entries.Where(e => e.guid != gameGuid).Select(e => e.guid).ToList())
                settings.RemoveAssetEntry(stale);
            string menuGuid = AssetDatabase.AssetPathToGUID(MenuBankPath);
            if (settings.FindAssetEntry(menuGuid) != null) settings.RemoveAssetEntry(menuGuid); // must stay in .data

            // A clip that is itself Addressable (another group) would be duplicated or moved: refuse.
            foreach (var (_, clip) in gameSfx)
            {
                AddressableAssetEntry clipEntry = settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(clip)));
                if (clipEntry != null)
                    return $"FAIL {AssetDatabase.GetAssetPath(clip)} is also an Addressable entry of group {clipEntry.parentGroup?.Name}";
            }

            bool changed = false;
            var gameSo = new SerializedObject(gameBank);
            WriteEntries(gameSo.FindProperty("_sfx"), gameSfx);
            WriteEntries(gameSo.FindProperty("_ui"), Array.Empty<(int, AudioClip)>());
            WriteEntries(gameSo.FindProperty("_music"), Array.Empty<(int, AudioClip)>());
            gameSo.FindProperty("_musicTracks").arraySize = 0;
            gameSo.FindProperty("_gameBankSfx").arraySize = 0;
            SetReference(gameSo.FindProperty("_gameSfxBank"), "");
            changed |= Apply(gameSo, gameBank);

            var menuSo = new SerializedObject(menuBank);
            WriteEntries(menuSo.FindProperty("_sfx"), menuSfx);
            WriteEntries(menuSo.FindProperty("_ui"), ui);
            WriteEntries(menuSo.FindProperty("_music"), music);
            SerializedProperty srcTracks = libSo.FindProperty("_musicTracks");
            SerializedProperty dstTracks = menuSo.FindProperty("_musicTracks");
            dstTracks.arraySize = srcTracks.arraySize;
            for (int i = 0; i < srcTracks.arraySize; i++)
            {
                SerializedProperty src = srcTracks.GetArrayElementAtIndex(i);
                SerializedProperty dst = dstTracks.GetArrayElementAtIndex(i);
                dst.FindPropertyRelative("m_AssetGUID").stringValue = src.FindPropertyRelative("m_AssetGUID").stringValue;
                dst.FindPropertyRelative("m_SubObjectName").stringValue = src.FindPropertyRelative("m_SubObjectName").stringValue;
            }
            SerializedProperty bankTypes = menuSo.FindProperty("_gameBankSfx");
            var gameTypes = gameSfx.Select(e => e.Item1).Distinct().OrderBy(v => v).ToList();
            bankTypes.arraySize = gameTypes.Count;
            for (int i = 0; i < gameTypes.Count; i++) bankTypes.GetArrayElementAtIndex(i).intValue = gameTypes[i];
            SetReference(menuSo.FindProperty("_gameSfxBank"), gameGuid);
            changed |= Apply(menuSo, menuBank);

            if (changed || schemaChanged) AssetDatabase.SaveAssets();

            int gameClipCount = gameSfx.Select(e => e.Item2).Distinct().Count();
            return $"OK audio banks{(changed ? " rewritten" : " unchanged")}: menu bank {menuSfx.Count} SFX + {ui.Count} UI + {music.Count} music, " +
                   $"game SFX bank {gameSfx.Count} SFX ({gameClipCount} clips), {watch.ElapsedMilliseconds} ms";
        }

        /// <summary>Clips the player build ships in .data without the banks: build scenes, preloaded assets, Resources.</summary>
        private static HashSet<string> CollectShippedClips(HashSet<string> skip, out string libraryReachedFrom)
        {
            libraryReachedFrom = null;
            var roots = new List<string>();
            foreach (EditorBuildSettingsScene s in EditorBuildSettings.scenes)
                if (s.enabled) roots.Add(s.path);
            foreach (UnityEngine.Object asset in PlayerSettings.GetPreloadedAssets())
                if (asset != null) roots.Add(AssetDatabase.GetAssetPath(asset));
            foreach (string guid in AssetDatabase.FindAssets("", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.Contains("/Resources/") && !path.Contains("/Editor/") && !AssetDatabase.IsValidFolder(path)) roots.Add(path);
            }

            var clips = new HashSet<string>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<string>();
            foreach (string root in roots)
                if (!skip.Contains(root) && seen.Add(root)) queue.Enqueue(root);

            while (queue.Count > 0)
            {
                string path = queue.Dequeue();
                if (AssetDatabase.GetMainAssetTypeAtPath(path) == typeof(AudioClip)) { clips.Add(path); continue; }
                foreach (string dep in AssetDatabase.GetDependencies(path, false))
                {
                    if (dep == LibraryPath && libraryReachedFrom == null) libraryReachedFrom = path;
                    if (skip.Contains(dep) || dep.EndsWith(".cs", StringComparison.Ordinal)) continue;
                    if (seen.Add(dep)) queue.Enqueue(dep);
                }
            }
            return clips;
        }

        private static List<(int, AudioClip)> ReadEntries(SerializedProperty list)
        {
            var result = new List<(int, AudioClip)>();
            for (int i = 0; i < list.arraySize; i++)
            {
                SerializedProperty element = list.GetArrayElementAtIndex(i);
                var clip = element.FindPropertyRelative("clip").objectReferenceValue as AudioClip;
                if (clip != null) result.Add((element.FindPropertyRelative("type").intValue, clip));
            }
            return result;
        }

        private static void WriteEntries(SerializedProperty list, IReadOnlyList<(int type, AudioClip clip)> entries)
        {
            list.arraySize = entries.Count;
            for (int i = 0; i < entries.Count; i++)
            {
                SerializedProperty element = list.GetArrayElementAtIndex(i);
                element.FindPropertyRelative("type").intValue = entries[i].type;
                element.FindPropertyRelative("clip").objectReferenceValue = entries[i].clip;
            }
        }

        private static void SetReference(SerializedProperty reference, string guid)
        {
            reference.FindPropertyRelative("m_AssetGUID").stringValue = guid;
            reference.FindPropertyRelative("m_SubObjectName").stringValue = "";
        }

        private static bool Apply(SerializedObject so, AudioBankSO bank)
        {
            if (!so.ApplyModifiedPropertiesWithoutUndo()) return false;
            bank.ResetLookup();
            EditorUtility.SetDirty(bank);
            return true;
        }

        private static AudioBankSO LoadOrCreate(string path)
        {
            var bank = AssetDatabase.LoadAssetAtPath<AudioBankSO>(path);
            if (bank != null) return bank;
            bank = ScriptableObject.CreateInstance<AudioBankSO>();
            AssetDatabase.CreateAsset(bank, path);
            return bank;
        }
    }

    /// <summary>The Sound Catalog (or anyone) saved AudioLibrary: regenerate the banks once the import settles.</summary>
    internal sealed class AudioBanksAutoRebuild : AssetPostprocessor
    {
        [NoAutoStaticsCleanup] private static bool s_pending;

        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            if (s_pending || Array.IndexOf(imported, AudioBanksBuilder.LibraryPath) < 0) return;
            s_pending = true;
            EditorApplication.delayCall += () =>
            {
                s_pending = false;
                if (BuildPipeline.isBuildingPlayer) return;
                string result = AudioBanksBuilder.Run();
                if (result.StartsWith("FAIL", StringComparison.Ordinal)) Debug.LogError("[AudioBanks] " + result);
                else Debug.Log("[AudioBanks] " + result);
            };
        }
    }

    /// <summary>Before every player build, ahead of Addressables (callbackOrder 1), so the bundle matches AudioLibrary.</summary>
    internal sealed class AudioBanksBuildStep : BuildPlayerProcessor
    {
        public override int callbackOrder => 0;

        public override void PrepareForBuild(BuildPlayerContext buildPlayerContext)
        {
            string result = AudioBanksBuilder.Run();
            if (result.StartsWith("FAIL", StringComparison.Ordinal)) throw new BuildFailedException("[AudioBanks] " + result);
            Debug.Log("[AudioBanks] " + result);
        }
    }
}
