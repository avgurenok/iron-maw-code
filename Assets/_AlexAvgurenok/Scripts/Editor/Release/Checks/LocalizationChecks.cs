using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Avgurenok.Gameplay;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;

namespace Avgurenok.Editor.Release.Checks
{
    internal static class LocAudit
    {
        public const string RuPath = "Assets/_AlexAvgurenok/Localization/ru.txt";

        public static List<LocTable.Row> Rows() =>
            File.Exists(RuPath) ? LocTable.Rows(File.ReadAllText(RuPath), RuPath).ToList() : null;
    }

    /// <summary>ru.txt health: duplicates, untranslated rows, lines over their character budget.</summary>
    internal sealed class RuTableCheck : ReleaseCheck
    {
        public override string Category => "Localization";
        public override string Name => "ru.txt table";
        public override string Description =>
            "Duplicate English keys (the second row is ignored), empty translations (English shows in RU) and translations longer than the " +
            "row's max (overflows the paper UI). Glossary: memory card project_iron_maw_localization.";

        public override void Run(ReleaseAuditContext ctx)
        {
            var rows = LocAudit.Rows();
            if (rows == null) { ctx.Fail("ru.txt missing", LocAudit.RuPath); return; }
            var dup = rows.GroupBy(r => r.English).Where(g => g.Count() > 1).ToList();
            ctx.Each(AuditSeverity.Fail, dup, g => $"Duplicate key (lines {string.Join(", ", g.Select(r => r.LineNumber))}): {g.Key}", _ => LocAudit.RuPath);
            var empty = rows.Where(r => string.IsNullOrEmpty(r.Translation)).ToList();
            ctx.Each(AuditSeverity.Warn, empty, r => $"Untranslated (line {r.LineNumber}): {r.English}", _ => LocAudit.RuPath);
            // A note starting with '!' marks an accepted overflow ("!4 over max; no shorter plain word...").
            var tooLong = rows.Where(r => r.Max > 0 && !string.IsNullOrEmpty(r.Translation) && !r.Note.StartsWith("!")
                                          && r.Translation.Split('\n').Any(l => Shown(l).Length > r.Max)).ToList();
            ctx.Each(AuditSeverity.Warn, tooLong, r => $"Over {r.Max} chars (line {r.LineNumber}): {r.Translation.Replace("\n", " / ")}", _ => LocAudit.RuPath);
            ctx.Pass($"{rows.Count} rows");
        }

        /// <summary>Line as shown: "{0:000}" counts as its format width, "{0}" as 2 characters.</summary>
        private static string Shown(string line) =>
            Regex.Replace(line, @"\{\d+(?::([^}]*))?\}", m => new string('0', m.Groups[1].Success ? m.Groups[1].Value.Length : 2));
    }

    /// <summary>English keys used by code (Loc.T/Loc.F literals) and by LocText components in shipping content that have no RU row.</summary>
    internal sealed class LocKeysCoveredCheck : ReleaseCheck
    {
        [NoAutoStaticsCleanup] private static readonly Regex CodeKey = new(@"Loc\.[TF]\(\s*""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled);
        [NoAutoStaticsCleanup] private static readonly Regex Doc = new(@"^--- !u!", RegexOptions.Multiline | RegexOptions.Compiled);

        public override string Category => "Localization";
        public override string Name => "Keys without a Russian row";
        public override int Order => 10;
        public override bool Slow => true;
        public override string Description =>
            "Literal keys of Loc.T/Loc.F in runtime code and LocText._key in shipping scenes/prefabs that ru.txt lacks: English shows in RU. " +
            "Runtime cross-check: cheat loc.missing after playing in RU.";

        public override void Run(ReleaseAuditContext ctx)
        {
            var rows = LocAudit.Rows();
            if (rows == null) { ctx.Fail("ru.txt missing", LocAudit.RuPath); return; }
            var have = new HashSet<string>(rows.Where(r => !string.IsNullOrEmpty(r.Translation)).Select(r => r.English));
            var listed = new HashSet<string>(rows.Select(r => r.English));

            var missing = new Dictionary<string, string>(); // key -> where
            foreach (string file in ReleaseAuditUtil.RuntimeScripts())
            foreach (Match m in CodeKey.Matches(File.ReadAllText(file)))
            {
                string key = Regex.Unescape(m.Groups[1].Value);
                if (key.Length > 0 && !listed.Contains(key)) missing.TryAdd(key, file);
            }

            string locTextGuid = LocTextScriptGuid();
            int locTexts = 0;
            if (locTextGuid != null)
            {
                foreach (string file in ctx.Session.ShippingDependencies.Where(p => p.StartsWith("Assets/") && (p.EndsWith(".prefab") || p.EndsWith(".unity"))))
                {
                    string text = File.ReadAllText(file);
                    if (!text.Contains(locTextGuid)) continue;
                    foreach (string doc in Doc.Split(text))
                    {
                        if (!doc.Contains(locTextGuid)) continue;
                        locTexts++;
                        string key = ReadYamlString(doc, "_key");
                        if (!string.IsNullOrEmpty(key) && !listed.Contains(key)) missing.TryAdd(key, file);
                    }
                }
            }
            else ctx.Warn("LocText script not found: scene keys not checked");

            ctx.Each(AuditSeverity.Warn, missing.ToList(), kv => $"No RU row: \"{kv.Key.Replace("\n", "\\n")}\" ({Path.GetFileName(kv.Value)})", kv => kv.Value);
            ctx.Pass($"{have.Count} translated keys; {locTexts} LocText components scanned");
        }

        private static string LocTextScriptGuid()
        {
            foreach (string guid in AssetDatabase.FindAssets("LocText t:MonoScript"))
            {
                string p = AssetDatabase.GUIDToAssetPath(guid);
                if (Path.GetFileName(p) == "LocText.cs") return guid;
            }
            return null;
        }

        /// <summary>Single-line YAML scalar: plain, 'single' or "double" quoted.</summary>
        private static string ReadYamlString(string doc, string field)
        {
            string v = ReleaseAuditUtil.YamlValue(doc, field);
            if (string.IsNullOrEmpty(v)) return v;
            if (v.Length >= 2 && v[0] == '\'' && v[^1] == '\'') return v.Substring(1, v.Length - 2).Replace("''", "'");
            if (v.Length >= 2 && v[0] == '"' && v[^1] == '"') return Regex.Unescape(v.Substring(1, v.Length - 2));
            return v;
        }
    }
}
