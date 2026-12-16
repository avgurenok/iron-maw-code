using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Bulk AudioImporter settings: collect clips from folders (recursive) and files, apply a partial preset, audit clips
    /// still on Unity's default import settings. Backs the Audio Import window and the agent CLI
    /// (<see cref="Cli"/>, AgentScripts/audioimport.sh).
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class AudioImportTool
    {
        public const string AudioRoot = "Assets/_AlexAvgurenok/Audio";
        private const int MaxCliLines = 300;

        public sealed class ApplyResult
        {
            public readonly List<(string path, string diff)> Changed = new();
            public readonly List<string> Errors = new();
            public int Unchanged;
            public bool DryRun;

            public override string ToString()
            {
                var sb = new StringBuilder();
                sb.Append(DryRun ? "DRY RUN: " : "").Append($"{Changed.Count} changed, {Unchanged} unchanged, {Errors.Count} errors\n");
                foreach (var (path, diff) in Changed.Take(MaxCliLines)) sb.Append(Short(path)).Append(": ").Append(diff).Append('\n');
                if (Changed.Count > MaxCliLines) sb.Append($"... {Changed.Count - MaxCliLines} more\n");
                foreach (var e in Errors) sb.Append("ERROR ").Append(e).Append('\n');
                return sb.ToString().TrimEnd();
            }
        }

        /// <summary>
        /// Resolves targets (folders recurse; paths may be relative to <see cref="AudioRoot"/>) to sorted distinct clip
        /// paths. <paramref name="nameFilter"/> is a case-insensitive regex on the file name.
        /// </summary>
        public static List<string> Collect(IEnumerable<string> targets, string nameFilter, List<string> errors)
        {
            Regex filter = null;
            if (!string.IsNullOrWhiteSpace(nameFilter))
            {
                try { filter = new Regex(nameFilter, RegexOptions.IgnoreCase); }
                catch (ArgumentException ex) { errors.Add($"bad match regex '{nameFilter}': {ex.Message}"); return new List<string>(); }
            }

            var result = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var raw in targets)
            {
                string path = Resolve(raw);
                if (path == null) continue;
                if (AssetDatabase.IsValidFolder(path))
                {
                    foreach (var guid in AssetDatabase.FindAssets("t:AudioClip", new[] { path }))
                    {
                        string p = AssetDatabase.GUIDToAssetPath(guid);
                        if (AssetImporter.GetAtPath(p) is AudioImporter) result.Add(p);
                    }
                }
                else if (AssetImporter.GetAtPath(path) is AudioImporter)
                {
                    result.Add(path);
                }
                else
                {
                    errors.Add($"not an audio clip or folder: {raw}");
                }
            }
            return filter == null
                ? result.ToList()
                : result.Where(p => filter.IsMatch(System.IO.Path.GetFileName(p))).ToList();
        }

        private static string Resolve(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string p = raw.Trim().Replace('\\', '/').TrimEnd('/');
            if (p.StartsWith("Assets/", StringComparison.Ordinal) || p == "Assets" || p.StartsWith("Packages/", StringComparison.Ordinal))
                return p;
            return $"{AudioRoot}/{p}";
        }

        public static ApplyResult Apply(IReadOnlyList<string> clips, AudioImportPreset preset, bool dryRun)
        {
            var result = new ApplyResult { DryRun = dryRun };
            if (!preset.HasAnyChange)
            {
                result.Errors.Add("preset changes nothing: enable at least one field");
                return result;
            }

            if (!dryRun) DeselectTargets(clips);
            var diff = new List<string>();
            var toImport = new List<string>();
            try
            {
                for (int i = 0; i < clips.Count; i++)
                {
                    string path = clips[i];
                    if (!dryRun && clips.Count > 20 &&
                        EditorUtility.DisplayCancelableProgressBar("Audio Import", path, (float)i / clips.Count))
                    {
                        result.Errors.Add($"cancelled at {i}/{clips.Count}");
                        break;
                    }
                    if (AssetImporter.GetAtPath(path) is not AudioImporter imp)
                    {
                        result.Errors.Add($"no AudioImporter: {path}");
                        continue;
                    }
                    diff.Clear();
                    try
                    {
                        if (!preset.ApplyTo(imp, diff, !dryRun))
                        {
                            result.Unchanged++;
                            continue;
                        }
                    }
                    catch (ArgumentException ex)
                    {
                        result.Errors.Add($"{path}: {ex.Message}");
                        continue;
                    }
                    result.Changed.Add((path, string.Join(", ", diff)));
                    if (!dryRun)
                    {
                        EditorUtility.SetDirty(imp);
                        AssetDatabase.WriteImportSettingsIfDirty(path);
                        toImport.Add(path);
                    }
                }

                if (toImport.Count > 0)
                {
                    AssetDatabase.StartAssetEditing();
                    try
                    {
                        foreach (var p in toImport) AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceUpdate);
                    }
                    finally
                    {
                        AssetDatabase.StopAssetEditing();
                    }
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            if (!dryRun && result.Changed.Count > 0)
                Debug.Log($"[AudioImportTool] {preset.Summary()}: {result.Changed.Count} clips reimported, {result.Unchanged} unchanged");
            foreach (var e in result.Errors) Debug.LogError($"[AudioImportTool] {e}");
            return result;
        }

        /// <summary>
        /// An open importer Inspector keeps its own copy of the settings and writes it back over ours on reimport
        /// (seen 2026-12-09: Web quality flipped back to the inspector's value on every other apply). Drop the targets
        /// from the selection first.
        /// </summary>
        private static void DeselectTargets(IReadOnlyList<string> clips)
        {
            var set = new HashSet<string>(clips, StringComparer.Ordinal);
            var keep = Selection.objects.Where(o => !set.Contains(AssetDatabase.GetAssetPath(o))).ToArray();
            if (keep.Length != Selection.objects.Length) Selection.objects = keep;
        }

        /// <summary>
        /// True when the importer still looks freshly imported: Decompress On Load, Vorbis at 100%, preserved sample
        /// rate, not forced to mono, no platform overrides. Preload/background are ignored (their defaults moved
        /// between Unity versions).
        /// </summary>
        public static bool IsUnityDefault(AudioImporter imp)
        {
            var s = imp.defaultSampleSettings;
            return s.loadType == AudioClipLoadType.DecompressOnLoad
                   && s.compressionFormat == AudioCompressionFormat.Vorbis
                   && s.quality >= 0.995f
                   && s.sampleRateSetting == AudioSampleRateSetting.PreserveSampleRate
                   && !imp.forceToMono
                   && OverrideCount(imp) == 0;
        }

        public static int OverrideCount(AudioImporter imp) =>
            new SerializedObject(imp).FindProperty("m_PlatformSettingOverrides.Array.size")?.intValue ?? 0;

        /// <summary>Clips under the given roots (default: <see cref="AudioRoot"/>) still on Unity's default settings.</summary>
        public static List<string> Audit(params string[] roots)
        {
            var errors = new List<string>();
            var clips = Collect(roots is { Length: > 0 } ? roots : new[] { AudioRoot }, null, errors);
            foreach (var e in errors) Debug.LogError($"[AudioImportTool] audit: {e}");
            return clips.Where(p => AssetImporter.GetAtPath(p) is AudioImporter imp && IsUnityDefault(imp)).ToList();
        }

        /// <summary>Compact current settings, e.g. "Decompress Vorbis q25 22050 preload0 mono1 norm1 bg0 | Standalone: ...".</summary>
        public static string Describe(AudioImporter imp)
        {
            var sb = new StringBuilder();
            AppendSample(sb, imp.defaultSampleSettings);
            sb.Append(imp.forceToMono ? " mono1" : " mono0")
              .Append(AudioImportPreset.ReadNormalize(imp) ? " norm1" : " norm0")
              .Append(imp.loadInBackground ? " bg1" : " bg0");
            if (imp.ambisonic) sb.Append(" ambi1");
            if (OverrideCount(imp) > 0)
            {
                foreach (var platform in new[] { "Standalone", AudioImportPreset.Web, "Android", "iOS" })
                {
                    if (!imp.ContainsSampleSettingsOverride(platform)) continue;
                    sb.Append(" | ").Append(platform == AudioImportPreset.Web ? "Web" : platform).Append(": ");
                    AppendSample(sb, imp.GetOverrideSampleSettings(platform));
                }
            }
            return sb.ToString();
        }

        private static void AppendSample(StringBuilder sb, AudioImporterSampleSettings s)
        {
            string load = s.loadType switch
            {
                AudioClipLoadType.DecompressOnLoad => "Decompress",
                AudioClipLoadType.CompressedInMemory => "Compressed",
                _ => "Streaming",
            };
            sb.Append(load).Append(' ').Append(s.compressionFormat)
              .Append(" q").Append(Mathf.RoundToInt(s.quality * 100f))
              .Append(' ').Append(AudioImportPreset.RateText(s.sampleRateSetting, s.sampleRateOverride))
              .Append(s.preloadAudioData ? " preload1" : " preload0");
        }

        /// <summary>
        /// Web consistency: every clip needs a Web override (else Web silently uses Default) whose Load Type and Preload
        /// match the desktop ones. Returns (path, problem) for clips that fail.
        /// </summary>
        public static List<(string path, string problem)> WebAudit(params string[] roots)
        {
            var errors = new List<string>();
            var clips = Collect(roots is { Length: > 0 } ? roots : new[] { AudioRoot }, null, errors);
            foreach (var e in errors) Debug.LogError($"[AudioImportTool] web audit: {e}");
            var result = new List<(string, string)>();
            foreach (var p in clips)
            {
                if (AssetImporter.GetAtPath(p) is not AudioImporter imp) continue;
                if (!imp.ContainsSampleSettingsOverride(AudioImportPreset.Web)) { result.Add((p, "no Web override")); continue; }
                var w = imp.GetOverrideSampleSettings(AudioImportPreset.Web);
                var d = AudioImportPreset.DesktopSettings(imp);
                var issues = new List<string>();
                if (w.loadType != d.loadType) issues.Add($"load {w.loadType} vs desktop {d.loadType}");
                if (w.preloadAudioData != d.preloadAudioData) issues.Add($"preload {(w.preloadAudioData ? 1 : 0)} vs desktop {(d.preloadAudioData ? 1 : 0)}");
                if (issues.Count > 0) result.Add((p, string.Join(", ", issues)));
            }
            return result;
        }

        /// <summary>
        /// Imported (compressed) size for the ACTIVE build target, from AudioImporter's internal compSize — the same
        /// number as "Imported Size" in the inspector. -1 if Unity renamed it.
        /// </summary>
        public static int ImportedSize(AudioImporter imp)
        {
            var prop = typeof(AudioImporter).GetProperty("compSize", System.Reflection.BindingFlags.Instance |
                                                                       System.Reflection.BindingFlags.NonPublic |
                                                                       System.Reflection.BindingFlags.Public);
            return prop?.GetValue(imp) is int size ? size : -1;
        }

        public static long TotalImportedSize(IEnumerable<string> clips) =>
            clips.Select(p => AssetImporter.GetAtPath(p) as AudioImporter).Where(i => i != null)
                 .Sum(i => (long)Math.Max(0, ImportedSize(i)));

        public readonly struct SizeRow
        {
            public readonly string Path;
            public readonly int Bytes;
            public readonly float Seconds;
            public SizeRow(string path, int bytes, float seconds) { Path = path; Bytes = bytes; Seconds = seconds; }
        }

        /// <summary>
        /// Clips under the roots sorted by imported size (ACTIVE build target), heaviest first. buildOnly keeps clips
        /// the player actually contains (WebAudioMixerProfileBaker.CollectBuildClips); exclude = regex on the path.
        /// </summary>
        public static List<SizeRow> SizeAudit(string root, bool buildOnly, string exclude, List<string> errors)
        {
            var clips = Collect(new[] { string.IsNullOrWhiteSpace(root) ? AudioRoot : root }, null, errors);
            if (buildOnly)
            {
                var build = new HashSet<string>(WebAudioMixerProfileBaker.CollectBuildClips(), StringComparer.Ordinal);
                clips = clips.Where(build.Contains).ToList();
            }
            if (!string.IsNullOrWhiteSpace(exclude))
            {
                try
                {
                    var rx = new Regex(exclude, RegexOptions.IgnoreCase);
                    clips = clips.Where(p => !rx.IsMatch(p)).ToList();
                }
                catch (ArgumentException ex)
                {
                    errors.Add($"bad exclude regex '{exclude}': {ex.Message}");
                }
            }
            return clips.Select(p =>
                        {
                            var imp = (AudioImporter)AssetImporter.GetAtPath(p);
                            var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(p);
                            return new SizeRow(p, ImportedSize(imp), clip != null ? clip.length : 0f);
                        })
                        .OrderByDescending(r => r.Bytes)
                        .ToList();
        }

        public static string ActiveTargetLabel() => EditorUserBuildSettings.activeBuildTarget switch
        {
            BuildTarget.WebGL => "Web",
            BuildTarget.StandaloneWindows or BuildTarget.StandaloneWindows64 => "Windows (desktop)",
            BuildTarget.StandaloneOSX => "macOS (desktop)",
            BuildTarget.StandaloneLinux64 => "Linux (desktop)",
            var t => t.ToString(),
        };

        /// <summary>Settings combos with clip counts, most common first.</summary>
        public static List<(string settings, List<string> clips)> Groups(IEnumerable<string> clips) =>
            clips.Select(p => (p, imp: AssetImporter.GetAtPath(p) as AudioImporter))
                 .Where(t => t.imp != null)
                 .GroupBy(t => Describe(t.imp))
                 .OrderByDescending(g => g.Count())
                 .Select(g => (g.Key, g.Select(t => t.p).ToList()))
                 .ToList();

        public static string Short(string path) =>
            path.StartsWith(AudioRoot + "/", StringComparison.Ordinal) ? path.Substring(AudioRoot.Length + 1) : path;

        public const string CliHelp =
            "audioimport <command> [targets...] [key=value...]\n" +
            "  targets: folders (recursive) or clips; 'Assets/...' or relative to " + AudioRoot + "\n" +
            "  audit [roots]            clips still on Unity default import settings\n" +
            "  show <targets>           current settings per clip\n" +
            "  groups <targets>         settings combos with counts (+ up to 3 example clips)\n" +
            "  webaudit [roots]         clips without a Web override or with Web load/preload != desktop\n" +
            "  sizes <targets>          imported size per clip for the ACTIVE build target + total\n" +
            "  heaviest [root] [top=N] [exclude=regex] [all=1]  build clips by imported size, heaviest first\n" +
            "  set <targets> key=value  apply; dry=1 previews\n" +
            "  presets                  list stored presets (" + AudioImportPresetStore.FilePath + ")\n" +
            "  savepreset <name> key=value  add/overwrite a preset (preset=<base> + overrides allowed)\n" +
            "  delpreset <name>         delete a preset\n" +
            "  keys: preset=<stored name>, platform=default|standalone|web, clear=standalone|web,\n" +
            "        fromdesktop=1 (web: load+preload copied per clip from desktop; web is always AAC 44100),\n" +
            "        load=decompress|compressed|streaming, format=vorbis|pcm|adpcm|aac|mp3, quality=1..100,\n" +
            "        rate=preserve|optimize|8000|11025|22050|44100|48000, preload|mono|normalize|background|ambisonic=0|1,\n" +
            "        match=<regex on file name>, dry=1";

        /// <summary>Agent entry: arguments separated by tabs (see AgentScripts/audioimport.sh). Returns a text report.</summary>
        public static string Cli(string args)
        {
            var tokens = (args ?? "").Split('\t').Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
            if (tokens.Count == 0 || tokens[0] is "help" or "-h" or "--help") return CliHelp;

            string command = tokens[0].ToLowerInvariant();
            var targets = new List<string>();
            var preset = new AudioImportPreset();
            var errors = new List<string>();
            string match = null, exclude = null;
            bool dry = false, allClips = false;
            int top = 20;
            foreach (var t in tokens.Skip(1))
            {
                int eq = t.IndexOf('=');
                if (eq <= 0) { targets.Add(t); continue; }
                string key = t.Substring(0, eq), value = t.Substring(eq + 1);
                if (key.Equals("match", StringComparison.OrdinalIgnoreCase)) match = value;
                else if (key.Equals("dry", StringComparison.OrdinalIgnoreCase)) dry = value.Trim() is "1" or "true" or "on";
                else if (key.Equals("exclude", StringComparison.OrdinalIgnoreCase)) exclude = value;
                else if (key.Equals("all", StringComparison.OrdinalIgnoreCase)) allClips = value.Trim() is "1" or "true" or "on";
                else if (key.Equals("top", StringComparison.OrdinalIgnoreCase))
                {
                    if (!int.TryParse(value.Trim(), out top) || top < 1) errors.Add($"top: '{value}' (positive integer)");
                }
                else if (preset.Parse(key, value) is { } err) errors.Add(err);
            }
            if (errors.Count > 0) return "ERROR " + string.Join("\nERROR ", errors) + "\n\n" + CliHelp;

            switch (command)
            {
                case "audit":
                {
                    var list = Audit(targets.ToArray());
                    if (match != null) list = list.Where(p => Regex.IsMatch(System.IO.Path.GetFileName(p), match, RegexOptions.IgnoreCase)).ToList();
                    return $"{list.Count} clips on Unity default import settings" +
                           (list.Count > 0 ? ":\n" + string.Join("\n", list.Take(MaxCliLines).Select(Short)) : "");
                }
                case "heaviest":
                {
                    var rows = SizeAudit(targets.FirstOrDefault(), !allClips, exclude, errors);
                    long total = rows.Sum(r => (long)Math.Max(0, r.Bytes));
                    var sb = new StringBuilder($"{rows.Count} clips, target {ActiveTargetLabel()}, total {total / 1048576f:0.00} MB, " +
                                               $"top {Math.Min(top, rows.Count)} = {rows.Take(top).Sum(r => (long)r.Bytes) / 1048576f:0.00} MB\n");
                    foreach (var r in rows.Take(top))
                        sb.Append($"{r.Bytes / 1024f,7:0} KB {r.Seconds,6:0.0}s  {Short(r.Path)}\n");
                    foreach (var e in errors) sb.Append("ERROR ").Append(e).Append('\n');
                    return sb.ToString().TrimEnd();
                }
                case "webaudit":
                {
                    var list = WebAudit(targets.ToArray());
                    return $"{list.Count} clips not consistent on Web" +
                           (list.Count > 0 ? ":\n" + string.Join("\n", list.Take(MaxCliLines).Select(t => $"{Short(t.path)}: {t.problem}")) : "");
                }
                case "presets":
                    return string.Join("\n", AudioImportPresetStore.All().Select(p => $"{p.name}: {p.Summary()}"));
                case "savepreset":
                {
                    if (targets.Count != 1) return "ERROR savepreset needs exactly one name\n\n" + CliHelp;
                    if (!preset.HasAnyChange) return "ERROR preset changes nothing: give at least one key";
                    AudioImportPresetStore.Save(targets[0], preset);
                    return $"saved {targets[0]}: {preset.Summary()}";
                }
                case "delpreset":
                    if (targets.Count != 1) return "ERROR delpreset needs exactly one name";
                    return AudioImportPresetStore.Delete(targets[0]) ? $"deleted {targets[0]}" : $"ERROR no preset '{targets[0]}'";
                case "show":
                case "groups":
                case "sizes":
                case "set":
                {
                    if (targets.Count == 0) return "ERROR no targets\n\n" + CliHelp;
                    var clips = Collect(targets, match, errors);
                    string err = errors.Count > 0 ? "\nERROR " + string.Join("\nERROR ", errors) : "";
                    if (command == "set") return Apply(clips, preset, dry) + err;
                    if (command == "sizes")
                        return $"{clips.Count} clips, target {ActiveTargetLabel()}, total {TotalImportedSize(clips) / 1048576f:0.00} MB\n" +
                               string.Join("\n", clips.Take(MaxCliLines).Select(p =>
                                   $"{Short(p)}: {ImportedSize((AudioImporter)AssetImporter.GetAtPath(p)) / 1024f:0.0} KB")) + err;
                    if (command == "show")
                        return $"{clips.Count} clips\n" + string.Join("\n", clips.Take(MaxCliLines).Select(p =>
                            $"{Short(p)}: {Describe((AudioImporter)AssetImporter.GetAtPath(p))}")) + err;
                    return $"{clips.Count} clips\n" + string.Join("\n", Groups(clips).Select(g =>
                        $"{g.clips.Count,4}  {g.settings}\n      e.g. {string.Join(", ", g.clips.Take(3).Select(Short))}")) + err;
                }
                default:
                    return $"ERROR unknown command '{command}'\n\n" + CliHelp;
            }
        }
    }
}
