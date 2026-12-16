using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor.Release
{
    /// <summary>
    /// IRON MAW/Release/Release Audit: run all release checks (or one category / one check), read findings,
    /// ping assets, apply offered fixes. Results live only in this window (lost on domain reload; rerun).
    /// </summary>
    public sealed class ReleaseAuditWindow : EditorWindow
    {
        [NonSerialized] private List<ReleaseCheck> _checks;
        [NonSerialized] private readonly Dictionary<ReleaseCheck, ReleaseCheckResult> _results = new();
        [NonSerialized] private readonly HashSet<ReleaseCheck> _open = new();
        [NonSerialized] private string _lastRun;
        [SerializeField] private bool _hidePass = true;
        private Vector2 _scroll;

        [NonSerialized] private GUIStyle _wrap;

        [MenuItem("IRON MAW/Release/Release Audit", priority = 0)]
        public static void Open() => GetWindow<ReleaseAuditWindow>("Release Audit").Show();

        [MenuItem("IRON MAW/Release/Open Last Audit Report", priority = 20)]
        private static void OpenReport()
        {
            if (System.IO.File.Exists(ReleaseAudit.ReportPath)) EditorUtility.OpenWithDefaultApp(ReleaseAudit.ReportPath);
            else Debug.LogWarning($"[ReleaseAudit] no report yet at {ReleaseAudit.ReportPath}");
        }

        private void OnEnable() => _checks = ReleaseAudit.CreateChecks();

        private void OnGUI()
        {
            _wrap ??= new GUIStyle(EditorStyles.label) { wordWrap = true, richText = false };
            _checks ??= ReleaseAudit.CreateChecks();

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                if (GUILayout.Button("Run all", EditorStyles.toolbarButton, GUILayout.Width(70))) RunChecks(_checks);
                if (GUILayout.Button(new GUIContent("Run quick", "Skips checks marked slow"), EditorStyles.toolbarButton, GUILayout.Width(75)))
                    RunChecks(_checks.Where(c => !c.Slow).ToList());
                if (GUILayout.Button(new GUIContent("Problems only", "Reruns the checks that ended WARN or FAIL"), EditorStyles.toolbarButton, GUILayout.Width(95)))
                    RunChecks(_checks.Where(c => _results.TryGetValue(c, out var r) && r.Worst >= AuditSeverity.Warn).ToList());
                GUILayout.FlexibleSpace();
                _hidePass = GUILayout.Toggle(_hidePass, "Hide PASS lines", EditorStyles.toolbarButton);
                if (GUILayout.Button("Report", EditorStyles.toolbarButton, GUILayout.Width(55))) OpenReport();
                if (GUILayout.Button(new GUIContent("Rescan", "Rediscover check classes"), EditorStyles.toolbarButton, GUILayout.Width(55)))
                {
                    _checks = ReleaseAudit.CreateChecks();
                    _results.Clear();
                }
            }

            if (_results.Count > 0)
                EditorGUILayout.HelpBox($"{_lastRun}   {ReleaseAudit.Summary(_results.Values.ToList())}",
                    _results.Values.Any(r => r.Worst == AuditSeverity.Fail) ? MessageType.Error
                    : _results.Values.Any(r => r.Worst == AuditSeverity.Warn) ? MessageType.Warning : MessageType.Info);
            else
                EditorGUILayout.HelpBox($"{_checks.Count} checks found. Run all before every itch upload. A new system adds a ReleaseCheck subclass (Editor/Release/Checks).", MessageType.None);

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            string category = null;
            foreach (var c in _checks)
            {
                if (c.Category != category)
                {
                    category = c.Category;
                    EditorGUILayout.Space(4);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUILayout.LabelField(category, EditorStyles.boldLabel);
                        if (GUILayout.Button("Run " + category, EditorStyles.miniButton, GUILayout.Width(110)))
                        {
                            string cat = category;
                            RunChecks(_checks.Where(x => x.Category == cat).ToList());
                            GUIUtility.ExitGUI();
                        }
                    }
                }
                DrawCheck(c);
            }
            EditorGUILayout.EndScrollView();
        }

        private void DrawCheck(ReleaseCheck c)
        {
            _results.TryGetValue(c, out var r);
            using (new EditorGUILayout.HorizontalScope())
            {
                var old = GUI.color;
                GUI.color = r == null ? Color.gray : Tint(r.Worst);
                GUILayout.Label(r == null ? "----" : ReleaseAudit.Label(r.Worst), EditorStyles.miniButton, GUILayout.Width(44));
                GUI.color = old;

                string title = c.Name + (c.Slow ? "  (slow)" : "") + (c.Mutates ? "  (writes)" : "");
                if (r != null) title += $"   {r.Seconds:0.0}s";
                bool open = _open.Contains(c);
                bool nowOpen = EditorGUILayout.Foldout(open, new GUIContent(title, c.Description), true);
                if (nowOpen != open) { if (nowOpen) _open.Add(c); else _open.Remove(c); }
                if (GUILayout.Button("Run", EditorStyles.miniButton, GUILayout.Width(40)))
                {
                    RunChecks(new List<ReleaseCheck> { c });
                    _open.Add(c);
                    GUIUtility.ExitGUI();
                }
            }
            if (r == null || !_open.Contains(c)) return;

            EditorGUI.indentLevel += 2;
            if (!string.IsNullOrEmpty(c.Description)) EditorGUILayout.LabelField(c.Description, EditorStyles.wordWrappedMiniLabel);
            foreach (var f in r.Findings.OrderByDescending(f => f.Severity))
            {
                if (_hidePass && f.Severity == AuditSeverity.Pass && r.Findings.Count > 1) continue;
                using (new EditorGUILayout.HorizontalScope())
                {
                    var old = GUI.contentColor;
                    GUI.contentColor = Tint(f.Severity);
                    EditorGUILayout.LabelField(ReleaseAudit.Label(f.Severity), GUILayout.Width(70));
                    GUI.contentColor = old;
                    EditorGUILayout.SelectableLabel(f.Message, _wrap, GUILayout.Height(_wrap.CalcHeight(new GUIContent(f.Message), position.width - 260)));
                    if (!string.IsNullOrEmpty(f.AssetPath) && GUILayout.Button(new GUIContent("Ping", f.AssetPath), EditorStyles.miniButton, GUILayout.Width(40)))
                    {
                        var obj = AssetDatabase.LoadMainAssetAtPath(f.AssetPath);
                        if (obj != null) { EditorGUIUtility.PingObject(obj); Selection.activeObject = obj; }
                    }
                    if (f.Fix != null && GUILayout.Button(f.Fix.Label, EditorStyles.miniButton, GUILayout.Width(110)))
                    {
                        ApplyFix(c, f.Fix);
                        GUIUtility.ExitGUI();
                    }
                }
            }
            EditorGUI.indentLevel -= 2;
        }

        private void ApplyFix(ReleaseCheck c, AuditFix fix)
        {
            try
            {
                string msg = fix.Apply();
                Debug.Log($"[ReleaseAudit] fix '{fix.Label}' on {c.Category}/{c.Name}: {msg}");
            }
            catch (Exception e) { Debug.LogException(new Exception($"[ReleaseAudit] fix '{fix.Label}' on {c.Category}/{c.Name} threw", e)); }
            RunChecks(new List<ReleaseCheck> { c });
        }

        private void RunChecks(List<ReleaseCheck> checks)
        {
            if (checks.Count == 0) return;
            var results = ReleaseAudit.Run(checks);
            foreach (var r in results)
            {
                _results[r.Check] = r;
                if (r.Worst >= AuditSeverity.Warn) _open.Add(r.Check);
            }
            _lastRun = DateTime.Now.ToString("HH:mm:ss");
            ReleaseAudit.WriteReport(_checks.Where(_results.ContainsKey).Select(c => _results[c]).ToList());
            Repaint();
        }

        private static Color Tint(AuditSeverity s) => s switch
        {
            AuditSeverity.Pass => new Color(0.45f, 0.9f, 0.45f),
            AuditSeverity.Info => new Color(0.6f, 0.8f, 1f),
            AuditSeverity.Warn => new Color(1f, 0.8f, 0.3f),
            _ => new Color(1f, 0.4f, 0.4f),
        };
    }
}
