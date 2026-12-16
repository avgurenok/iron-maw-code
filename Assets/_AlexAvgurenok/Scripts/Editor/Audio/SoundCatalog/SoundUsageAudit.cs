using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Avgurenok.API;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Sound usage audit for the Sound Catalog. Users are every scene, prefab and ScriptableObject under
    /// <see cref="Root"/> (folders named *Obsolete* and Editor folders do not count) plus AudioLibrary (SFX/UI/Music lists and the Music Pool).
    /// - Direct: clips a scene/prefab/SO references itself (AudioSource or any AudioClip field), not via AudioLibrary.
    /// - Unused: clips under Root nobody references: free to bind to a new type or delete.
    /// - Dead entries: AudioLibrary entries whose enum value nothing uses (runtime code or serialized enum values,
    ///   incl. SFXRangePicker ranges, GroundSurfaceSounds ClipRange, FrictionSFXLibrarySO name prefix).
    /// </summary>
    [NoAutoStaticsCleanup]
    internal static class SoundUsageAudit
    {
        public const string Root = "Assets/_AlexAvgurenok";
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        private static readonly string[] HolderExtensions = { ".prefab", ".unity", ".asset", ".controller", ".overrideController", ".playable" };
        private static readonly Regex CodeRef = new(@"\b(SFXType|UISoundType|MusicType)\.(\w+)", RegexOptions.Compiled);

        public sealed class ClipRow
        {
            public string ClipPath;
            public int Bytes;
            public float Seconds;
            public bool InBuild;
            public bool InLibrary;
            public readonly List<string> Holders = new();
        }

        public sealed class DeadEntry
        {
            public SoundEnumDefinition Def;
            public int Value;
            public string Name;
            public string ClipPath;
            public int Bytes;
            public bool ClipStillUsed;
        }

        public sealed class Result
        {
            public readonly List<ClipRow> Direct = new();
            public readonly List<ClipRow> Unused = new();
            public readonly List<DeadEntry> Dead = new();
            public readonly List<string> Notes = new();
            public double Seconds;
        }

        /// <summary>Not a real user: obsolete folders and editor-only assets (builder donors never ship).</summary>
        public static bool Ignored(string path) =>
            path.IndexOf("Obsolete", StringComparison.OrdinalIgnoreCase) >= 0 || path.Contains("/Editor/");

        // ---------- Clip references ----------

        /// <summary>Direct references and unused clips. Cheap: asset dependencies only, scenes stay closed.</summary>
        public static Result ScanClips(AudioLibrarySO library)
        {
            var sw = Stopwatch.StartNew();
            var result = new Result();
            var libraryClips = LibraryClipPaths(library);
            var buildClips = new HashSet<string>(WebAudioMixerProfileBaker.CollectBuildClips(), StringComparer.Ordinal);
            string libraryPath = AssetDatabase.GetAssetPath(library);

            var holdersByClip = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var holderPaths = AssetDatabase.FindAssets("", new[] { Root })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => HolderExtensions.Any(e => p.EndsWith(e, StringComparison.OrdinalIgnoreCase)) && p != libraryPath && !Ignored(p))
                .Distinct().ToList();
            try
            {
                for (int i = 0; i < holderPaths.Count; i++)
                {
                    string holder = holderPaths[i];
                    if (i % 50 == 0) EditorUtility.DisplayProgressBar("Sound usage audit", holder, (float)i / holderPaths.Count);
                    foreach (string dep in AssetDatabase.GetDependencies(holder, false))
                    {
                        if (AssetDatabase.GetMainAssetTypeAtPath(dep) != typeof(AudioClip)) continue;
                        if (!holdersByClip.TryGetValue(dep, out var list)) holdersByClip[dep] = list = new List<string>();
                        list.AddRange(Describe(holder, dep));
                    }
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            foreach (var (clip, holders) in holdersByClip)
            {
                var row = MakeRow(clip, buildClips, libraryClips);
                row.Holders.AddRange(holders);
                result.Direct.Add(row);
            }

            foreach (string clip in AssetDatabase.FindAssets("t:AudioClip", new[] { Root }).Select(AssetDatabase.GUIDToAssetPath).Distinct())
                if (!libraryClips.Contains(clip) && !holdersByClip.ContainsKey(clip))
                    result.Unused.Add(MakeRow(clip, buildClips, libraryClips));

            result.Direct.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
            result.Unused.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
            result.Seconds = sw.Elapsed.TotalSeconds;
            return result;
        }

        private static ClipRow MakeRow(string clip, HashSet<string> build, HashSet<string> library)
        {
            var asset = AssetDatabase.LoadAssetAtPath<AudioClip>(clip);
            return new ClipRow
            {
                ClipPath = clip,
                Bytes = AssetImporter.GetAtPath(clip) is AudioImporter imp ? AudioImportTool.ImportedSize(imp) : -1,
                Seconds = asset != null ? asset.length : 0f,
                InBuild = build.Contains(clip),
                InLibrary = library.Contains(clip),
            };
        }

        public static HashSet<string> LibraryClipPaths(AudioLibrarySO library)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (library == null) return set;
            foreach (var def in SoundEnumDefinition.All)
                foreach (var clip in SoundLibraryAccess.ReadClips(library, def).Values)
                    if (clip != null) set.Add(AssetDatabase.GetAssetPath(clip));
            foreach (var track in library.MusicTracks)
                if (track != null && track.editorAsset != null) set.Add(AssetDatabase.GetAssetPath(track.editorAsset));
            return set;
        }

        /// <summary>"holder: GameObject/path Component.field" lines for one clip; scenes are named only (they stay closed).</summary>
        private static IEnumerable<string> Describe(string holder, string clipPath)
        {
            string shortHolder = holder.Substring(Root.Length + 1);
            var found = new List<string>();
            if (holder.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            {
                var root = AssetDatabase.LoadAssetAtPath<GameObject>(holder);
                if (root != null)
                    foreach (var c in root.GetComponentsInChildren<Component>(true).Where(c => c != null))
                        CollectFields(c, clipPath, ownOnly: true, found, $"{shortHolder}: {PathOf(c.transform)} ");
            }
            else if (holder.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var o in AssetDatabase.LoadAllAssetsAtPath(holder))
                    CollectFields(o, clipPath, ownOnly: false, found, $"{shortHolder}: ");
            }
            else if (holder.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
            {
                var scene = SceneManager.GetSceneByPath(holder);
                if (scene.isLoaded)
                    foreach (var go in scene.GetRootGameObjects())
                        foreach (var c in go.GetComponentsInChildren<Component>(true).Where(c => c != null))
                            CollectFields(c, clipPath, ownOnly: true, found, $"{shortHolder}: {PathOf(c.transform)} ");
                else found.Add($"{shortHolder} (open the scene to see the object)");
            }
            if (found.Count == 0) found.Add(shortHolder);
            return found;
        }

        private static void CollectFields(Object o, string clipPath, bool ownOnly, List<string> found, string prefix)
        {
            if (o == null) return;
            // Objects of a nested prefab report through that prefab unless this one overrides the field.
            bool nested = ownOnly && PrefabUtility.IsPartOfPrefabInstance(o);
            var it = new SerializedObject(o).GetIterator();
            while (it.Next(true))
            {
                if (it.propertyType != SerializedPropertyType.ObjectReference || it.objectReferenceValue is not AudioClip clip) continue;
                if (nested && !it.prefabOverride) continue;
                if (AssetDatabase.GetAssetPath(clip) != clipPath) continue;
                string flags = o is Behaviour b && !b.enabled ? " (disabled)" : "";
                if (o is Component comp && !ActiveInHierarchy(comp.transform)) flags += " (inactive)";
                if (o is AudioSource src && src.playOnAwake) flags += " (play on awake)";
                found.Add($"{prefix}{o.GetType().Name}.{it.propertyPath}{flags}");
            }
        }

        // activeInHierarchy is false for every prefab asset object (not in a scene), so walk activeSelf.
        private static bool ActiveInHierarchy(Transform t)
        {
            for (; t != null; t = t.parent)
                if (!t.gameObject.activeSelf) return false;
            return true;
        }

        private static string PathOf(Transform t)
        {
            string s = t.name;
            while (t.parent != null) { t = t.parent; s = t.name + "/" + s; }
            return s;
        }

        // ---------- Dead library entries ----------

        /// <summary>
        /// Library entries whose enum value nothing uses. Opens closed scenes under Root additively (and closes them),
        /// so it needs edit mode. Usages in ScriptableObject classes' code are skipped: those are field defaults and
        /// the .asset values are walked instead.
        /// </summary>
        public static void ScanDeadEntries(AudioLibrarySO library, Result result)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                result.Notes.Add("Dead-entry scan needs edit mode (it opens scenes).");
                return;
            }
            var sw = Stopwatch.StartNew();
            var used = SoundEnumDefinition.All.ToDictionary(d => d.EnumType, _ => new HashSet<int>());

            ScanCode(used);
            try
            {
                ScanSerialized(library, used);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            var clipUsers = new HashSet<string>(result.Direct.Select(r => r.ClipPath), StringComparer.Ordinal);
            foreach (var def in SoundEnumDefinition.All)
            {
                var clips = SoundLibraryAccess.ReadClips(library, def);
                var liveClips = new HashSet<string>(clips.Where(kv => used[def.EnumType].Contains(kv.Key) && kv.Value != null)
                                                         .Select(kv => AssetDatabase.GetAssetPath(kv.Value)), StringComparer.Ordinal);
                foreach (var (value, clip) in clips)
                {
                    if (used[def.EnumType].Contains(value)) continue;
                    string path = clip != null ? AssetDatabase.GetAssetPath(clip) : "";
                    result.Dead.Add(new DeadEntry
                    {
                        Def = def,
                        Value = value,
                        Name = Enum.IsDefined(def.EnumType, value) ? Enum.GetName(def.EnumType, value) : $"<unknown {value}>",
                        ClipPath = path,
                        Bytes = clip != null && AssetImporter.GetAtPath(path) is AudioImporter imp ? AudioImportTool.ImportedSize(imp) : 0,
                        ClipStillUsed = path.Length > 0 && (clipUsers.Contains(path) || liveClips.Contains(path)),
                    });
                }
                var silent = used[def.EnumType].Where(v => Enum.IsDefined(def.EnumType, v) && (!clips.TryGetValue(v, out var c) || c == null))
                                               .Select(v => Enum.GetName(def.EnumType, v)).Where(n => n != "None").ToList();
                if (silent.Count > 0)
                    result.Notes.Add($"{def.EnumType.Name} used but no clip (plays nothing): {string.Join(", ", silent.Take(20))}" +
                                     (silent.Count > 20 ? $" … +{silent.Count - 20}" : ""));
            }
            result.Dead.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
            result.Seconds += sw.Elapsed.TotalSeconds;
        }

        private static void ScanCode(Dictionary<Type, HashSet<int>> used)
        {
            foreach (string file in Directory.GetFiles("Assets", "*.cs", SearchOption.AllDirectories))
            {
                string p = file.Replace('\\', '/');
                if (p.Contains("/Editor/") || Ignored(p) || p.Contains("/Enums/Sounds/")) continue;
                string text = File.ReadAllText(p);
                if (!text.Contains("SFXType.") && !text.Contains("UISoundType.") && !text.Contains("MusicType.")) continue;
                var script = AssetDatabase.LoadAssetAtPath<MonoScript>(p);
                var cls = script != null ? script.GetClass() : null;
                if (cls != null && typeof(ScriptableObject).IsAssignableFrom(cls)) continue;
                foreach (Match m in CodeRef.Matches(text))
                {
                    var type = used.Keys.First(k => k.Name == m.Groups[1].Value);
                    if (Enum.TryParse(type, m.Groups[2].Value, out object v)) used[type].Add(Convert.ToInt32(v));
                }
            }
        }

        private static void ScanSerialized(AudioLibrarySO library, Dictionary<Type, HashSet<int>> used)
        {
            var walker = new Walker(used);
            var paths = AssetDatabase.FindAssets("", new[] { Root }).Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => (p.EndsWith(".prefab") || p.EndsWith(".asset")) && !Ignored(p)).Distinct().ToList();
            for (int i = 0; i < paths.Count; i++)
            {
                if (i % 50 == 0) EditorUtility.DisplayProgressBar("Sound usage audit", paths[i], (float)i / paths.Count);
                foreach (var o in AssetDatabase.LoadAllAssetsAtPath(paths[i]))
                    if (o != library) walker.WalkObject(o);
            }

            var scenes = AssetDatabase.FindAssets("t:Scene", new[] { Root }).Select(AssetDatabase.GUIDToAssetPath).Where(p => !Ignored(p)).ToList();
            foreach (string path in scenes)
            {
                EditorUtility.DisplayProgressBar("Sound usage audit", path, 1f);
                var scene = SceneManager.GetSceneByPath(path);
                bool opened = false;
                if (!scene.isLoaded)
                {
                    scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                    opened = true;
                }
                try
                {
                    foreach (var go in scene.GetRootGameObjects())
                        foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true))
                            walker.WalkObject(mb);
                }
                finally
                {
                    if (opened) EditorSceneManager.CloseScene(scene, true);
                }
            }
        }

        /// <summary>Collects sound enum values from Unity-serialized fields of a MonoBehaviour/ScriptableObject graph.</summary>
        private sealed class Walker
        {
            private readonly Dictionary<Type, HashSet<int>> _used;
            private readonly HashSet<object> _visited = new();
            private readonly MethodInfo _resolveRange = typeof(SFXRangePicker).GetMethod("ResolveRange", BindingFlags.Instance | BindingFlags.NonPublic);

            public Walker(Dictionary<Type, HashSet<int>> used) => _used = used;

            public void WalkObject(Object o)
            {
                if (o is not MonoBehaviour && o is not ScriptableObject) return;
                if (o.GetType().Name == "FrictionSFXLibrarySO" &&
                    o.GetType().GetField("_namePrefix", Fields)?.GetValue(o) is string prefix && prefix.Length > 0)
                {
                    foreach (SFXType v in Enum.GetValues(typeof(SFXType)))
                        if (v.ToString().StartsWith(prefix, StringComparison.Ordinal)) _used[typeof(SFXType)].Add((int)v);
                }
                Walk(o, 0);
            }

            private void Walk(object o, int depth)
            {
                if (o == null || depth > 12) return;
                var t = o.GetType();
                if (t.IsEnum)
                {
                    if (_used.TryGetValue(t, out var set)) set.Add(Convert.ToInt32(o));
                    return;
                }
                if (t.IsPrimitive || o is string || (o is Object && depth > 0)) return;
                if (!t.IsValueType && !_visited.Add(o)) return;

                if (o is SFXRangePicker && _resolveRange != null && _resolveRange.Invoke(o, null) is SFXType[] range)
                    foreach (var v in range) _used[typeof(SFXType)].Add((int)v);
                if (t.Name == "ClipRange" && t.GetField("First") is { } first && t.GetField("Last") is { } last)
                {
                    int a = (int)first.GetValue(o), b = (int)last.GetValue(o);
                    if (b == (int)SFXType.None) b = a;
                    foreach (SFXType v in Enum.GetValues(typeof(SFXType)))
                        if ((int)v >= Math.Min(a, b) && (int)v <= Math.Max(a, b)) _used[typeof(SFXType)].Add((int)v);
                }

                if (o is IEnumerable items)
                {
                    foreach (var item in items) Walk(item, depth + 1);
                    return;
                }
                for (var tt = t; tt != null && tt != typeof(object) && tt != typeof(Object) && tt != typeof(MonoBehaviour) && tt != typeof(ScriptableObject); tt = tt.BaseType)
                    foreach (var f in tt.GetFields(Fields))
                        if (!f.IsNotSerialized && (f.IsPublic || f.IsDefined(typeof(SerializeField), true) || f.IsDefined(typeof(SerializeReference), true)))
                            Walk(f.GetValue(o), depth + 1);
            }
        }

        /// <summary>Removes the given entries from the library list (with Undo).</summary>
        public static void RemoveEntries(AudioLibrarySO library, SoundEnumDefinition def, ICollection<int> values)
        {
            var so = new SerializedObject(library);
            var list = so.FindProperty(def.LibraryListField);
            for (int i = list.arraySize - 1; i >= 0; i--)
                if (values.Contains(list.GetArrayElementAtIndex(i).FindPropertyRelative("type").intValue))
                    list.DeleteArrayElementAtIndex(i);
            so.ApplyModifiedProperties();
            AssetDatabase.SaveAssetIfDirty(library);
            Debug.Log($"[SoundUsageAudit] Removed {values.Count} {def.EnumType.Name} entries from {library.name}.", library);
        }
    }

    /// <summary>Agent entry: <c>unity command script eval "return Avgurenok.Editor.SoundUsageAuditCli.Run(true);"</c>.</summary>
    [NoAutoStaticsCleanup]
    public static class SoundUsageAuditCli
    {
        public static string Run(bool dead)
        {
            var library = SoundLibraryAccess.FindLibrary();
            var r = SoundUsageAudit.ScanClips(library);
            if (dead) SoundUsageAudit.ScanDeadEntries(library, r);
            static string Kb(int b) => $"{b / 1024f,5:0} KB";
            string Short(string p) => p.StartsWith(SoundUsageAudit.Root + "/") ? p.Substring(SoundUsageAudit.Root.Length + 1) : p;
            var sb = new System.Text.StringBuilder();
            sb.Append($"{r.Seconds:0.0}s, target {AudioImportTool.ActiveTargetLabel()}: direct {r.Direct.Count}, unused {r.Unused.Count}" +
                      (dead ? $", dead entries {r.Dead.Count}" : "") + "\n");
            foreach (var n in r.Notes) sb.Append("NOTE ").Append(n).Append('\n');
            sb.Append("== DIRECT\n");
            foreach (var d in r.Direct)
                sb.Append($"{Kb(d.Bytes)} {(d.InBuild ? "build" : "-----")} {(d.InLibrary ? "lib" : "---")} {Short(d.ClipPath)}\n")
                  .Append(string.Concat(d.Holders.Select(h => $"        <- {h}\n")));
            sb.Append("== UNUSED\n");
            foreach (var u in r.Unused) sb.Append($"{Kb(u.Bytes)} {(u.InBuild ? "BUILD" : "")} {Short(u.ClipPath)}\n");
            if (dead)
            {
                sb.Append("== DEAD ENTRIES\n");
                foreach (var d in r.Dead) sb.Append($"{Kb(d.Bytes)} {d.Def.EnumType.Name}.{d.Name} {(d.ClipStillUsed ? "(clip still used)" : "")} {Short(d.ClipPath)}\n");
            }
            return sb.ToString();
        }
    }
}
