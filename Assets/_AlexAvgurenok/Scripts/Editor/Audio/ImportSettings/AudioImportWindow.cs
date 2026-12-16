using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Audio Import: drop folders/clips as targets (folders recurse), pick which importer fields to set, preview the
    /// diff and apply to every clip at once. Audit lists clips still on Unity's default import settings; Web check lists
    /// clips whose Web override is missing or disagrees with desktop.
    /// Same logic as the agent CLI (AudioImportTool.Cli, AgentScripts/audioimport.sh).
    /// </summary>
    [NoAutoStaticsCleanup]
    public sealed class AudioImportWindow : EditorWindow
    {
        private const string MENU = "IRON MAW/Audio/Audio Import";
        private static readonly string[] PlatformLabels = { "Default (no override)", "Desktop override (Standalone)", "Web override (WebGL)" };
        private static readonly string[] RateLabels = AudioImportPreset.SampleRates.Select(r => $"{r} Hz").ToArray();

        [SerializeField] private List<string> _targets = new();
        [SerializeField] private string _match = "";
        [SerializeField] private AudioImportPreset _preset = BuiltInDefault();
        [SerializeField] private string _newPresetName = "";
        [SerializeField] private string _auditRoot = AudioImportTool.AudioRoot;
        [SerializeField] private bool _showClips, _showGroups = true, _showAudit = true, _showSizes = true;
        [SerializeField] private string _sizeExclude = "/Music/";
        [SerializeField] private bool _sizeBuildOnly = true;
        [SerializeField] private int _sizeTop = 20;

        // Domain reload serializes private window fields too, so derived state is NonSerialized.
        [NonSerialized] private List<string> _clips;
        [NonSerialized] private List<string> _collectErrors = new();
        [NonSerialized] private List<(string settings, List<string> clips)> _groups;
        [NonSerialized] private AudioImportTool.ApplyResult _preview;
        [NonSerialized] private List<string> _audit;
        [NonSerialized] private List<(string path, string problem)> _webAudit;
        [NonSerialized] private long _totalSize = -1;
        [NonSerialized] private List<AudioImportTool.SizeRow> _sizeRows;
        [NonSerialized] private List<string> _sizeErrors = new();
        [NonSerialized] private List<AudioImportPreset> _store;
        [NonSerialized] private Vector2 _scroll;
        [NonSerialized] private GUIStyle _dropStyle, _wrapMini;

        [MenuItem(MENU)]
        public static void Open() => GetWindow<AudioImportWindow>("Audio Import").Show();

        private static AudioImportPreset BuiltInDefault()
        {
            var p = AudioImportPreset.BuiltIn[0].make();
            p.name = AudioImportPreset.BuiltIn[0].name;
            return p;
        }

        private void OnEnable() => Invalidate();

        private void OnProjectChange() => Invalidate();

        private void Invalidate()
        {
            _clips = null;
            _groups = null;
            _preview = null;
            _totalSize = -1;
        }

        private List<string> Clips
        {
            get
            {
                if (_clips != null) return _clips;
                _collectErrors = new List<string>();
                _clips = AudioImportTool.Collect(_targets, _match, _collectErrors);
                return _clips;
            }
        }

        private void OnGUI()
        {
            _dropStyle ??= new GUIStyle(EditorStyles.helpBox) { alignment = TextAnchor.MiddleCenter, fontSize = 12 };
            _wrapMini ??= new GUIStyle(EditorStyles.miniLabel) { wordWrap = true };

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            DrawBuildTarget();
            DrawTargets();
            EditorGUILayout.Space(8);
            DrawSettings();
            EditorGUILayout.Space(8);
            DrawApply();
            EditorGUILayout.Space(12);
            DrawSizeAudit();
            EditorGUILayout.Space(8);
            DrawAudit();
            EditorGUILayout.EndScrollView();
        }

        // ---------- Active build target ----------

        private void DrawBuildTarget()
        {
            bool web = EditorUserBuildSettings.activeBuildTarget == BuildTarget.WebGL;
            string label = AudioImportTool.ActiveTargetLabel();
            var old = GUI.backgroundColor;
            GUI.backgroundColor = web ? new Color(0.55f, 0.8f, 1f) : new Color(1f, 0.85f, 0.5f);
            EditorGUILayout.HelpBox(
                $"Active build target: {label.ToUpperInvariant()}. " +
                (web
                    ? "Web builds and Play Mode read the Web override (else Default), always AAC 44.1 kHz; Quality = AAC bitrate (96/128/160/192 kbps). Desktop sample rates do not apply here."
                    : "Desktop builds and Play Mode read the Desktop (Standalone) override, else Default. Web overrides are ignored on this target.") +
                " Sizes below are for this target.",
                MessageType.Info);
            GUI.backgroundColor = old;
        }

        // ---------- Targets ----------

        private void DrawTargets()
        {
            EditorGUILayout.LabelField("Targets", EditorStyles.boldLabel);
            var drop = GUILayoutUtility.GetRect(0, 44, GUILayout.ExpandWidth(true));
            GUI.Box(drop, "Drop folders or audio clips here (folders include all subfolders)", _dropStyle);
            HandleDrop(drop);

            int remove = -1;
            for (int i = 0; i < _targets.Count; i++)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    bool folder = AssetDatabase.IsValidFolder(_targets[i]);
                    var icon = EditorGUIUtility.IconContent(folder ? "Folder Icon" : "AudioClip Icon").image;
                    GUILayout.Label(icon, GUILayout.Width(18), GUILayout.Height(18));
                    if (GUILayout.Button(_targets[i], EditorStyles.label))
                        EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(_targets[i]));
                    if (GUILayout.Button("x", GUILayout.Width(22))) remove = i;
                }
            }
            if (remove >= 0) { _targets.RemoveAt(remove); Invalidate(); }

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Add Project Selection")) AddTargets(Selection.assetGUIDs.Select(AssetDatabase.GUIDToAssetPath));
                if (GUILayout.Button("Add Audio Root")) AddTargets(new[] { AudioImportTool.AudioRoot });
                if (GUILayout.Button("Clear", GUILayout.Width(60))) { _targets.Clear(); Invalidate(); }
            }

            EditorGUI.BeginChangeCheck();
            _match = EditorGUILayout.TextField(new GUIContent("Name filter (regex)", "Case-insensitive regex on the file name; empty = all."), _match);
            if (EditorGUI.EndChangeCheck()) Invalidate();

            var clips = Clips;
            foreach (var e in _collectErrors) EditorGUILayout.HelpBox(e, MessageType.Warning);
            if (_totalSize < 0 && clips.Count > 0) _totalSize = AudioImportTool.TotalImportedSize(clips);
            string size = clips.Count > 0 ? $", {_totalSize / 1048576f:0.00} MB imported for {AudioImportTool.ActiveTargetLabel()}" : "";
            _showClips = EditorGUILayout.Foldout(_showClips, $"{clips.Count} clips{size}", true);
            if (_showClips)
            {
                EditorGUI.indentLevel++;
                foreach (var p in clips.Take(500))
                    if (GUILayout.Button(AudioImportTool.Short(p), EditorStyles.miniLabel))
                        Selection.activeObject = AssetDatabase.LoadMainAssetAtPath(p);
                if (clips.Count > 500) EditorGUILayout.LabelField($"... {clips.Count - 500} more", EditorStyles.miniLabel);
                EditorGUI.indentLevel--;
            }

            _showGroups = EditorGUILayout.Foldout(_showGroups, "Current settings (combos)", true);
            if (_showGroups && clips.Count > 0)
            {
                _groups ??= AudioImportTool.Groups(clips);
                foreach (var (settings, groupClips) in _groups)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Label(groupClips.Count.ToString(), EditorStyles.boldLabel, GUILayout.Width(36));
                        GUILayout.Label(settings, _wrapMini);
                        if (GUILayout.Button("Select", EditorStyles.miniButton, GUILayout.Width(50)))
                            Selection.objects = groupClips.Select(AssetDatabase.LoadMainAssetAtPath).ToArray();
                    }
                }
            }
        }

        private void HandleDrop(Rect rect)
        {
            var e = Event.current;
            if (e.type is not (EventType.DragUpdated or EventType.DragPerform) || !rect.Contains(e.mousePosition)) return;
            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (e.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                AddTargets(DragAndDrop.paths);
            }
            e.Use();
        }

        private void AddTargets(IEnumerable<string> paths)
        {
            foreach (var raw in paths)
            {
                if (string.IsNullOrEmpty(raw)) continue;
                string p = raw.Replace('\\', '/');
                bool ok = AssetDatabase.IsValidFolder(p) || AssetImporter.GetAtPath(p) is AudioImporter;
                if (!ok)
                {
                    ShowNotification(new GUIContent($"Skipped (not a folder or clip): {p}"));
                    continue;
                }
                if (!_targets.Contains(p)) _targets.Add(p);
            }
            Invalidate();
            Repaint();
        }

        // ---------- Settings ----------

        private void DrawSettings()
        {
            EditorGUILayout.LabelField("Settings to apply (only checked fields change)", EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("Fill:", GUILayout.Width(50));
                using (new EditorGUI.DisabledScope(Selection.activeObject is not AudioClip))
                {
                    if (GUILayout.Button(new GUIContent("From selected clip", "Copy every field from the clip selected in the Project window."), EditorStyles.miniButton))
                    {
                        var p = _preset.Clone();
                        p.CaptureFrom((AudioImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(Selection.activeObject)));
                        SetPreset(p);
                    }
                }
                if (GUILayout.Button("None", EditorStyles.miniButton, GUILayout.Width(44)))
                    SetPreset(new AudioImportPreset { platform = _preset.platform });
            }
            DrawPresetStore();

            EditorGUI.BeginChangeCheck();
            var pr = _preset;
            int platformIndex = Mathf.Max(0, Array.IndexOf(AudioImportPreset.Platforms, pr.platform ?? ""));
            platformIndex = EditorGUILayout.Popup("Target", platformIndex, PlatformLabels);
            pr.platform = AudioImportPreset.Platforms[platformIndex];
            if (!pr.IsDefaultTarget)
                pr.clearOverride = EditorGUILayout.Toggle(new GUIContent("Remove override", "Delete this platform override instead of writing it."), pr.clearOverride);

            using (new EditorGUI.DisabledScope(!pr.IsDefaultTarget && pr.clearOverride))
            {
                bool fromDesktop = pr.IsWeb && pr.followDesktop;
                if (pr.IsWeb)
                    pr.followDesktop = EditorGUILayout.ToggleLeft(new GUIContent("Load Type + Preload = Desktop (per clip)",
                        "Each clip copies Load Type and Preload from its desktop settings (Standalone override, else Default)."), pr.followDesktop);
                using (new EditorGUI.DisabledScope(fromDesktop))
                    Row(ref pr.setLoadType, "Load Type", () => pr.loadType = (AudioClipLoadType)EditorGUILayout.EnumPopup(pr.loadType));
                if (pr.IsWeb)
                    ForcedRow("Compression", "AAC (forced by Unity on Web)");
                else
                    Row(ref pr.setFormat, "Compression", () => pr.format = (AudioCompressionFormat)EditorGUILayout.EnumPopup(pr.format));
                Row(ref pr.setQuality, "Quality %", () =>
                {
                    pr.quality = EditorGUILayout.IntSlider(pr.quality, 1, 100);
                    if (pr.IsWeb) GUILayout.Label($"~{AudioImportPreset.WebKbps(pr.quality / 100f)} kbps", GUILayout.Width(70));
                });
                if (pr.IsWeb)
                    ForcedRow("Sample Rate", "44100 Hz (forced by Unity on Web; the lo-fi sound comes from the jslib)");
                else Row(ref pr.setSampleRate, "Sample Rate", () =>
                {
                    pr.sampleRateSetting = (AudioSampleRateSetting)EditorGUILayout.EnumPopup(pr.sampleRateSetting, GUILayout.Width(160));
                    if (pr.sampleRateSetting == AudioSampleRateSetting.OverrideSampleRate)
                    {
                        int ri = Mathf.Max(0, Array.IndexOf(AudioImportPreset.SampleRates, pr.sampleRate));
                        pr.sampleRate = AudioImportPreset.SampleRates[EditorGUILayout.Popup(ri, RateLabels)];
                    }
                });
                using (new EditorGUI.DisabledScope(fromDesktop))
                    Row(ref pr.setPreload, "Preload Audio Data", () => pr.preload = EditorGUILayout.Toggle(pr.preload));
            }
            EditorGUILayout.LabelField("Importer-wide (all platforms)", EditorStyles.miniBoldLabel);
            Row(ref pr.setMono, "Force To Mono", () => pr.mono = EditorGUILayout.Toggle(pr.mono));
            Row(ref pr.setNormalize, "Normalize (mono only)", () => pr.normalize = EditorGUILayout.Toggle(pr.normalize));
            Row(ref pr.setBackground, "Load In Background", () => pr.loadInBackground = EditorGUILayout.Toggle(pr.loadInBackground));
            Row(ref pr.setAmbisonic, "Ambisonic", () => pr.ambisonic = EditorGUILayout.Toggle(pr.ambisonic));
            if (EditorGUI.EndChangeCheck()) _preview = null;

            EditorGUILayout.LabelField("Summary: " + pr.Summary(), _wrapMini);
        }

        private static void ForcedRow(string label, string value)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(label, GUILayout.Width(170));
                GUILayout.Label(value, EditorStyles.miniLabel);
            }
        }

        private static void Row(ref bool enabled, string label, Action field)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                enabled = EditorGUILayout.ToggleLeft(label, enabled, GUILayout.Width(170));
                using (new EditorGUI.DisabledScope(!enabled)) field();
            }
        }

        private void DrawPresetStore()
        {
            _store ??= AudioImportPresetStore.All();
            const int perRow = 5;
            for (int i = 0; i < _store.Count; i += perRow)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(i == 0 ? "Presets:" : "", GUILayout.Width(50));
                    foreach (var p in _store.Skip(i).Take(perRow))
                    {
                        bool current = string.Equals(p.name, _preset.name, StringComparison.OrdinalIgnoreCase);
                        if (GUILayout.Toggle(current, p.name, EditorStyles.miniButton) && !current) LoadPreset(p);
                    }
                }
            }

            var loaded = _store.FirstOrDefault(p => string.Equals(p.name, _preset.name, StringComparison.OrdinalIgnoreCase));
            bool modified = loaded != null && JsonUtility.ToJson(loaded) != JsonUtility.ToJson(_preset);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(loaded == null ? "Unsaved" : modified ? $"'{loaded.name}' *modified" : $"'{loaded.name}'",
                                EditorStyles.miniBoldLabel, GUILayout.Width(150));
                using (new EditorGUI.DisabledScope(!modified))
                {
                    if (GUILayout.Button(new GUIContent("Overwrite", "Save the fields below into the loaded preset."), EditorStyles.miniButton))
                        SavePreset(loaded.name);
                    if (GUILayout.Button(new GUIContent("Revert", "Reload the loaded preset."), EditorStyles.miniButton))
                        LoadPreset(loaded);
                }
                using (new EditorGUI.DisabledScope(loaded == null))
                {
                    if (GUILayout.Button("Delete", EditorStyles.miniButton) &&
                        EditorUtility.DisplayDialog("Audio Import", $"Delete preset '{loaded.name}'?", "Delete", "Cancel"))
                    {
                        AudioImportPresetStore.Delete(loaded.name);
                        _preset.name = "";
                        _store = null;
                    }
                }
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                _newPresetName = EditorGUILayout.TextField("New name", _newPresetName);
                string n = _newPresetName?.Trim() ?? "";
                using (new EditorGUI.DisabledScope(n.Length == 0))
                {
                    if (GUILayout.Button(new GUIContent("Save as", "Save the fields below as a preset (asks before overwriting)."), EditorStyles.miniButton, GUILayout.Width(60)))
                    {
                        bool exists = _store.Any(p => string.Equals(p.name, n, StringComparison.OrdinalIgnoreCase));
                        if (!exists || EditorUtility.DisplayDialog("Audio Import", $"Preset '{n}' exists. Overwrite?", "Overwrite", "Cancel"))
                            SavePreset(n);
                    }
                    using (new EditorGUI.DisabledScope(loaded == null))
                    {
                        if (GUILayout.Button(new GUIContent("Rename", "Rename the loaded preset."), EditorStyles.miniButton, GUILayout.Width(60)))
                        {
                            try
                            {
                                AudioImportPresetStore.Rename(loaded.name, n);
                                _preset.name = n;
                                _store = null;
                            }
                            catch (ArgumentException ex)
                            {
                                ShowNotification(new GUIContent(ex.Message));
                            }
                        }
                    }
                }
            }
            EditorGUILayout.LabelField($"Stored in {AudioImportPresetStore.FilePath} (versioned).", EditorStyles.miniLabel);
        }

        private void SavePreset(string name)
        {
            AudioImportPresetStore.Save(name, _preset);
            _preset.name = name;
            _newPresetName = "";
            _store = null;
            GUI.FocusControl(null);
            ShowNotification(new GUIContent($"Saved '{name}'"));
        }

        private void LoadPreset(AudioImportPreset stored)
        {
            _preset = stored.Clone();
            _preview = null;
            GUI.FocusControl(null);
        }

        private void OnFocus() => _store = null;

        private void SetPreset(AudioImportPreset p)
        {
            p.name = _preset.name;
            p.platform = _preset.platform;
            p.clearOverride = _preset.clearOverride;
            _preset = p;
            _preview = null;
            GUI.FocusControl(null);
        }

        // ---------- Apply ----------

        private void DrawApply()
        {
            var clips = Clips;
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(clips.Count == 0 || !_preset.HasAnyChange))
                {
                    if (GUILayout.Button("Preview changes", GUILayout.Height(26)))
                        _preview = AudioImportTool.Apply(clips, _preset, dryRun: true);
                    if (GUILayout.Button($"Apply to {clips.Count} clips", GUILayout.Height(26)))
                    {
                        var dry = AudioImportTool.Apply(clips, _preset, dryRun: true);
                        if (dry.Changed.Count == 0)
                        {
                            ShowNotification(new GUIContent("Nothing to change"));
                        }
                        else if (EditorUtility.DisplayDialog("Audio Import",
                                     $"Reimport {dry.Changed.Count} of {clips.Count} clips with:\n{_preset.Summary()}", "Apply", "Cancel"))
                        {
                            _preview = AudioImportTool.Apply(clips, _preset, dryRun: false);
                            _groups = null;
                            _audit = null;
                            _webAudit = null;
                            _totalSize = -1;
                        }
                    }
                }
            }

            if (_preview == null) return;
            var r = _preview;
            EditorGUILayout.HelpBox((r.DryRun ? "Preview: " : "Applied: ") +
                                    $"{r.Changed.Count} changed, {r.Unchanged} unchanged, {r.Errors.Count} errors",
                                    r.Errors.Count > 0 ? MessageType.Warning : MessageType.Info);
            foreach (var e in r.Errors) EditorGUILayout.LabelField(e, _wrapMini);
            foreach (var (path, diff) in r.Changed.Take(300))
                EditorGUILayout.LabelField($"{AudioImportTool.Short(path)}: {diff}", _wrapMini);
            if (r.Changed.Count > 300) EditorGUILayout.LabelField($"... {r.Changed.Count - 300} more", EditorStyles.miniLabel);
        }

        // ---------- Size audit ----------

        private void DrawSizeAudit()
        {
            _showSizes = EditorGUILayout.Foldout(_showSizes, "Size audit: heaviest clips", true, EditorStyles.foldoutHeader);
            if (!_showSizes) return;
            EditorGUILayout.LabelField($"Imported size for the active target ({AudioImportTool.ActiveTargetLabel()}). On Web every clip is " +
                                       "AAC at a fixed bitrate, so size = length: only shorter loops/trimmed tails help, not lower rates.", _wrapMini);
            using (new EditorGUILayout.HorizontalScope())
            {
                _sizeBuildOnly = EditorGUILayout.ToggleLeft(new GUIContent("Build clips only", "Only clips the player contains (build scenes, preloaded assets, Resources)."),
                                                            _sizeBuildOnly, GUILayout.Width(120));
                GUILayout.Label("Exclude (regex)", GUILayout.Width(95));
                _sizeExclude = EditorGUILayout.TextField(_sizeExclude);
                GUILayout.Label("Top", GUILayout.Width(28));
                _sizeTop = Mathf.Clamp(EditorGUILayout.IntField(_sizeTop, GUILayout.Width(40)), 1, 1000);
                if (GUILayout.Button("Find heaviest", GUILayout.Width(100)))
                {
                    _sizeErrors = new List<string>();
                    _sizeRows = AudioImportTool.SizeAudit(_auditRoot, _sizeBuildOnly, _sizeExclude, _sizeErrors);
                }
            }
            foreach (var e in _sizeErrors) EditorGUILayout.HelpBox(e, MessageType.Warning);
            if (_sizeRows == null) return;

            long total = _sizeRows.Sum(r => (long)Math.Max(0, r.Bytes));
            var top = _sizeRows.Take(_sizeTop).ToList();
            long topBytes = top.Sum(r => (long)Math.Max(0, r.Bytes));
            EditorGUILayout.HelpBox($"{_sizeRows.Count} clips, {total / 1048576f:0.00} MB. Top {top.Count} = {topBytes / 1048576f:0.00} MB " +
                                    $"({(total > 0 ? 100f * topBytes / total : 0f):0}%).", MessageType.Info);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Use as targets"))
                {
                    _targets = top.Select(r => r.Path).ToList();
                    _match = "";
                    Invalidate();
                }
                if (GUILayout.Button("Select in Project"))
                    Selection.objects = top.Select(r => AssetDatabase.LoadMainAssetAtPath(r.Path)).ToArray();
            }
            foreach (var r in top)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label($"{r.Bytes / 1024f:0} KB", EditorStyles.miniBoldLabel, GUILayout.Width(64));
                    GUILayout.Label($"{r.Seconds:0.0} s", EditorStyles.miniLabel, GUILayout.Width(48));
                    GUILayout.Label(total > 0 ? $"{100f * r.Bytes / total:0.0}%" : "", EditorStyles.miniLabel, GUILayout.Width(40));
                    if (GUILayout.Button(AudioImportTool.Short(r.Path), EditorStyles.miniLabel))
                        EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(r.Path));
                }
            }
        }

        // ---------- Audit ----------

        private void DrawAudit()
        {
            _showAudit = EditorGUILayout.Foldout(_showAudit, "Audit: Unity defaults and Web check", true, EditorStyles.foldoutHeader);
            if (!_showAudit) return;
            DrawWebAudit();
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("Default = Decompress On Load, Vorbis 100%, Preserve sample rate, no mono, no platform overrides.", _wrapMini);
            using (new EditorGUILayout.HorizontalScope())
            {
                _auditRoot = EditorGUILayout.TextField("Root", _auditRoot);
                if (GUILayout.Button("Audit", GUILayout.Width(70))) _audit = AudioImportTool.Audit(_auditRoot);
            }
            if (_audit == null) return;

            EditorGUILayout.HelpBox(_audit.Count == 0 ? "No clips on default settings." : $"{_audit.Count} clips look untouched.",
                                    _audit.Count == 0 ? MessageType.Info : MessageType.Warning);
            if (_audit.Count == 0) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Use as targets"))
                {
                    _targets = new List<string>(_audit);
                    _match = "";
                    Invalidate();
                }
                if (GUILayout.Button("Select in Project"))
                    Selection.objects = _audit.Select(AssetDatabase.LoadMainAssetAtPath).ToArray();
            }
            foreach (var p in _audit.Take(500))
                if (GUILayout.Button(AudioImportTool.Short(p), EditorStyles.miniLabel))
                    EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(p));
        }

        private void DrawWebAudit()
        {
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("Web check: every clip has a Web override with desktop Load Type and Preload.", _wrapMini);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"Root: {_auditRoot}", EditorStyles.miniLabel);
                if (GUILayout.Button("Web check", GUILayout.Width(90))) _webAudit = AudioImportTool.WebAudit(_auditRoot);
            }
            if (_webAudit == null) return;

            EditorGUILayout.HelpBox(_webAudit.Count == 0 ? "All clips have a Web override that matches desktop." : $"{_webAudit.Count} clips need attention on Web.",
                                    _webAudit.Count == 0 ? MessageType.Info : MessageType.Warning);
            if (_webAudit.Count == 0) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Use as targets"))
                {
                    _targets = _webAudit.Select(t => t.path).ToList();
                    _match = "";
                    Invalidate();
                }
                if (GUILayout.Button("Select in Project"))
                    Selection.objects = _webAudit.Select(t => AssetDatabase.LoadMainAssetAtPath(t.path)).ToArray();
            }
            foreach (var (path, problem) in _webAudit.Take(500))
                if (GUILayout.Button($"{AudioImportTool.Short(path)}: {problem}", EditorStyles.miniLabel))
                    EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(path));
        }
    }
}
