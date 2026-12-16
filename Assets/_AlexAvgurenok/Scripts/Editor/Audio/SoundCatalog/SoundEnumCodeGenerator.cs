using System;
using Unity.Scripting.LifecycleManagement;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Writes a sound enum file in full from a SoundEnumEntry list and optionally renames member references
    /// in code. New members' clips can't go into AudioLibrary yet (values aren't compiled), so they wait in
    /// SessionState and are bound after the domain reload.
    ///
    /// Member values are serialized data. The generator never changes them: new members get max+1, and
    /// gaps left by hand-deleted members are never reused.
    ///
    /// Edits are written to disk at once but compiled in a batch: while uncompiled edits exist, auto refresh
    /// is held off, so the catalog keeps working on staged entries. CompileNow (button, window close,
    /// entering Play Mode) releases it and refreshes.
    /// </summary>
    [NoAutoStaticsCleanup]
    internal static class SoundEnumCodeGenerator
    {
        private const string PENDING_KEY = "IronMaw.SoundCatalog.PendingClips";
        private const string HOLD_KEY = "IronMaw.SoundCatalog.AutoRefreshHeld";
        private const string CODE_ROOT = "Assets/_AlexAvgurenok";
        private const string NAMESPACE = "Avgurenok.API";
        private const string NL = "\r\n";

        private static readonly Regex s_identifier = new(@"^[A-Za-z_][A-Za-z0-9_]*$");

        private static readonly HashSet<string> s_csharpKeywords = new()
        {
            "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const",
            "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern",
            "false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface",
            "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override",
            "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
            "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof",
            "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while",
        };

        [Serializable]
        private sealed class PendingClip
        {
            public string EnumType;
            public string Member;
            public string ClipGuid;
        }

        [Serializable]
        private sealed class PendingList
        {
            public List<PendingClip> Items = new();
        }

        /// <summary>True while the file is written but the domain hasn't reloaded yet; a second write would clobber the first.</summary>
        public static bool IsBusy =>
            EditorApplication.isCompiling || EditorApplication.isUpdating || s_awaitingReload;

        // Domain reload resets this. A failed compile means no reload, so it is cleared manually,
        // otherwise the catalog would stay stuck until Unity restarts.
        private static bool s_awaitingReload;

        /// <summary>The enum file differs from the compiled enum; auto refresh is held until CompileNow.</summary>
        // SessionState, because the Disallow/Allow counter is native and outlives a domain reload.
        public static bool HasUncompiled => SessionState.GetBool(HOLD_KEY, false);

        public static void CompileNow()
        {
            if (!HasUncompiled) return;
            ReleaseAutoRefresh();
            s_awaitingReload = true;
            AssetDatabase.Refresh();
        }

        private static void HoldAutoRefresh()
        {
            if (HasUncompiled) return;
            AssetDatabase.DisallowAutoRefresh();
            SessionState.SetBool(HOLD_KEY, true);
        }

        private static void ReleaseAutoRefresh()
        {
            if (!HasUncompiled) return;
            AssetDatabase.AllowAutoRefresh();
            SessionState.SetBool(HOLD_KEY, false);
        }

        public static string ValidateName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "Empty name.";
            if (!s_identifier.IsMatch(name)) return $"'{name}' is not a C# identifier (Latin letters, digits, _; must not start with a digit).";
            if (s_csharpKeywords.Contains(name)) return $"'{name}' is a C# keyword.";
            return null;
        }

        public static string ValidateGroup(string group)
        {
            if (group.IndexOfAny(new[] { '"', '\\', '\n', '\r' }) >= 0) return "Group cannot contain quotes, \\ or line breaks.";
            return null;
        }

        /// <summary>"snow_step-01" → "SnowStep": PascalCase without trailing digits; the catalog appends the index.</summary>
        public static string SuggestBaseName(string clipName)
        {
            var words = Regex.Split(clipName ?? "", @"[^A-Za-z0-9]+").Where(w => w.Length > 0);
            string pascal = string.Concat(words.Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1)));
            pascal = Regex.Replace(pascal, @"\d+$", "");
            if (pascal.Length == 0) return "";
            return char.IsDigit(pascal[0]) ? "Sfx" + pascal : pascal;
        }

        /// <summary>Next free index for BaseName{N} among existing members.</summary>
        public static int NextIndex(IEnumerable<SoundEnumEntry> entries, string baseName)
        {
            var pattern = new Regex("^" + Regex.Escape(baseName) + @"(\d+)$");
            int next = 0;
            foreach (var e in entries)
            {
                var m = pattern.Match(e.Name);
                if (m.Success) next = Math.Max(next, int.Parse(m.Groups[1].Value) + 1);
            }
            return next;
        }

        /// <summary>
        /// Regenerates the enum file. <paramref name="renames"/> (old → new) also rewrites "SFXType.Old" in all
        /// project .cs files. <paramref name="newClips"/> bind to AudioLibrary after compilation. Returns an error or null.
        /// </summary>
        public static string Commit(SoundEnumDefinition def, IReadOnlyList<SoundEnumEntry> entries,
            IReadOnlyDictionary<string, string> renames = null, IEnumerable<(string member, AudioClip clip)> newClips = null)
        {
            if (IsBusy) return "Unity is still compiling the previous edit. Please wait.";
            if (EditorUtility.scriptCompilationFailed)
                return "The project has compile errors: the in-memory enum may be stale and writing would lose edits. Fix compilation first.";

            string error = Validate(entries);
            if (error != null) return error;

            string path = def.FilePath;
            string source = Generate(def, entries);
            bool hasRenames = renames != null && renames.Count > 0;
            // No change means no compile and no reload to clear IsBusy.
            if (!hasRenames && File.Exists(path) && File.ReadAllText(path) == source) return null;
            File.WriteAllText(path, source, new UTF8Encoding(true));

            int touchedFiles = 0;
            if (hasRenames) touchedFiles = RewriteReferences(def, renames, path);

            // Values are known before compilation and AudioLibrary stores ints, so bind at once.
            if (newClips != null) BindNow(def, entries, newClips);

            Debug.Log($"[SoundCatalog] {def.EnumType.Name}: file regenerated ({entries.Count} members)" +
                      (touchedFiles > 0 ? $", references rewritten in {touchedFiles} file(s)." : "."));

            def.Stage(entries);
            HoldAutoRefresh();
            return null;
        }

        private static string Validate(IReadOnlyList<SoundEnumEntry> entries)
        {
            var names = new HashSet<string>();
            var values = new HashSet<int>();
            foreach (var e in entries)
            {
                string error = ValidateName(e.Name) ?? ValidateGroup(e.Group ?? "");
                if (error != null) return error;
                if (!names.Add(e.Name)) return $"Name '{e.Name}' appears twice.";
                if (!values.Add(e.Value)) return $"Value {e.Value} appears twice.";
            }
            return null;
        }

        public static string Generate(SoundEnumDefinition def, IEnumerable<SoundEnumEntry> entries)
        {
            var sb = new StringBuilder();
            void Line(string s = "") => sb.Append(s).Append(NL);

            Line("// <auto-generated>");
            Line("// Written by IRON MAW → Audio → Sound Catalog (SoundEnumCodeGenerator).");
            Line("// Hand edits are allowed, but the catalog regenerates the whole file and plain comments");
            Line("// are lost; put sound notes in SoundGroup(Note = \"...\").");
            Line("// Values are serialized data (prefabs, scenes, AudioLibrary): never changed or reused.");
            Line("// </auto-generated>");
            Line("namespace " + NAMESPACE);
            Line("{");
            Line("    /// <summary>");
            Line("    /// " + def.Summary);
            Line("    /// </summary>");
            Line("    public enum " + def.EnumType.Name);
            Line("    {");

            bool first = true;
            foreach (var group in SoundEnumDefinition.Sort(entries).GroupBy(e => e.Group ?? ""))
            {
                if (!first) Line();
                first = false;

                if (group.Key.Length > 0) Line("        // ── " + group.Key);
                foreach (var e in group)
                {
                    string attribute = "";
                    if (group.Key.Length > 0)
                    {
                        string note = string.IsNullOrWhiteSpace(e.Note) ? "" : $", Note = \"{Escape(e.Note)}\"";
                        attribute = $"[SoundGroup(\"{group.Key}\"{note})] ";
                    }
                    Line($"        {attribute}{e.Name} = {e.Value},");
                }
            }

            Line("    }");
            Line("}");
            return sb.ToString();
        }

        private static string Escape(string s) =>
            s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", " ");

        /// <summary>Rewrites "EnumName.Old" → "EnumName.New" (word-bounded) in all .cs files under CODE_ROOT.</summary>
        private static int RewriteReferences(SoundEnumDefinition def, IReadOnlyDictionary<string, string> renames, string skipPath)
        {
            string enumName = Regex.Escape(def.EnumType.Name);
            var regex = new Regex($@"\b{enumName}\s*\.\s*({string.Join("|", renames.Keys.Select(Regex.Escape))})\b");
            string skipFull = Path.GetFullPath(skipPath);
            int touched = 0;

            foreach (string file in Directory.EnumerateFiles(CODE_ROOT, "*.cs", SearchOption.AllDirectories))
            {
                if (Path.GetFullPath(file) == skipFull) continue;

                string text = File.ReadAllText(file);
                string replaced = regex.Replace(text, m => $"{def.EnumType.Name}.{renames[m.Groups[1].Value]}");
                if (replaced == text) continue;

                // Preserve the original BOM so the edit doesn't add diff noise.
                byte[] head = File.ReadAllBytes(file).Take(3).ToArray();
                bool bom = head.Length == 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF;
                File.WriteAllText(file, replaced, new UTF8Encoding(bom));
                touched++;
            }
            return touched;
        }

        private static void BindNow(SoundEnumDefinition def, IReadOnlyList<SoundEnumEntry> entries,
            IEnumerable<(string member, AudioClip clip)> clips)
        {
            var library = SoundLibraryAccess.FindLibrary();
            if (library == null) { QueueClips(def, clips); return; }

            var values = clips.Where(c => c.clip != null)
                .Select(c => (entries.First(e => e.Name == c.member).Value, c.clip)).ToList();
            if (values.Count > 0) SoundLibraryAccess.SetClips(library, def, values);
        }

        private static void QueueClips(SoundEnumDefinition def, IEnumerable<(string member, AudioClip clip)> clips)
        {
            var pending = LoadPending();
            foreach (var (member, clip) in clips)
            {
                if (clip == null) continue;
                string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(clip));
                pending.Items.Add(new PendingClip { EnumType = def.EnumType.FullName, Member = member, ClipGuid = guid });
            }
            SessionState.SetString(PENDING_KEY, JsonUtility.ToJson(pending));
        }

        private static PendingList LoadPending()
        {
            string json = SessionState.GetString(PENDING_KEY, "");
            return string.IsNullOrEmpty(json) ? new PendingList() : JsonUtility.FromJson<PendingList>(json) ?? new PendingList();
        }

        public static int PendingCount => LoadPending().Items.Count;

        [InitializeOnLoadMethod]
        private static void OnDomainReload()
        {
            // Any reload compiled the written file, so the hold is no longer needed.
            ReleaseAutoRefresh();
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingEditMode) CompileNow();
            };
            // AssetDatabase is still importing at domain load and delayCall from here never fired
            // (verified on 6000.7), so wait for idle via update.
            if (PendingCount > 0) EditorApplication.update += ApplyPendingWhenIdle;
            CompilationPipeline.compilationFinished += _ => EditorApplication.delayCall += () =>
            {
                if (EditorUtility.scriptCompilationFailed) s_awaitingReload = false;
            };
        }

        private static void ApplyPendingWhenIdle()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            EditorApplication.update -= ApplyPendingWhenIdle;
            ApplyPending();
        }

        private static void ApplyPending()
        {
            var pending = LoadPending();
            if (pending.Items.Count == 0) return;

            var library = SoundLibraryAccess.FindLibrary();
            if (library == null)
            {
                Debug.LogError("[SoundCatalog] AudioLibrarySO not found; new sound clips were not bound.");
                return;
            }

            var left = new PendingList();
            int bound = 0;
            foreach (var group in pending.Items.GroupBy(p => p.EnumType))
            {
                var def = SoundEnumDefinition.All.FirstOrDefault(d => d.EnumType.FullName == group.Key);
                if (def == null) continue;

                var clips = new List<(int, AudioClip)>();
                foreach (var item in group)
                {
                    var entry = def.Find(item.Member);
                    var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(AssetDatabase.GUIDToAssetPath(item.ClipGuid));
                    if (entry == null) { left.Items.Add(item); continue; }
                    if (clip != null) clips.Add((entry.Value, clip));
                }

                if (clips.Count == 0) continue;
                SoundLibraryAccess.SetClips(library, def, clips);
                bound += clips.Count;
            }

            SessionState.SetString(PENDING_KEY, JsonUtility.ToJson(left));
            if (bound > 0) Debug.Log($"[SoundCatalog] Clips bound in AudioLibrary: {bound}.", library);
            if (left.Items.Count > 0)
                Debug.LogWarning($"[SoundCatalog] {left.Items.Count} clip(s) are waiting for members not yet in the compiled enum " +
                                 "(compile failed?). They will bind after the next successful compile.");
        }
    }
}
