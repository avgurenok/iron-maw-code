using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Unity.Netcode;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;

namespace Avgurenok.Editor.Release.Checks
{
    /// <summary>YAML scan of shipping scenes/prefabs/assets: scripts and assets referenced by GUID that no longer exist.</summary>
    internal sealed class MissingReferencesCheck : ReleaseCheck
    {
        [NoAutoStaticsCleanup] private static readonly Regex ScriptRef = new(@"m_Script: \{fileID: -?\d+, guid: ([0-9a-f]{32})", RegexOptions.Compiled);
        [NoAutoStaticsCleanup] private static readonly Regex AnyRef = new(@"guid: ([0-9a-f]{32})", RegexOptions.Compiled);
        [NoAutoStaticsCleanup] private static readonly Regex FieldRef = new(@"(?:(?<!\w)(\w+): |- )\{fileID: -?\d+, guid: ([0-9a-f]{32})", RegexOptions.Compiled);
        // (?<!\w) is required: scenes hold 500k-char hex lines, and an unanchored \w+ retries from every char inside them (O(n^2), froze the editor).

        /// <summary>Dangling fields known to be harmless here (checked 2026-12-11), with the reason shown to the user.</summary>
        [NoAutoStaticsCleanup] private static readonly Dictionary<string, string> Harmless = new()
        {
            ["m_OcclusionCullingData"] = "the scene's old baked occlusion data was deleted; Unity just skips occlusion culling (the game doesn't use baked occlusion).",
            ["m_LightingDataAsset"] = "the scene's old baked lighting data was deleted; lighting is realtime + TrainBakedLight, Unity ignores the empty slot.",
            ["xrSystemData"] = "URP XR (VR) data, unused on WebGL/desktop.",
            ["m_defaultSpriteAsset"] = "TMP default emoji sprite sheet; only used by <sprite> tags, which the game doesn't use.",
        };

        public override string Category => "Content";
        public override string Name => "Missing scripts and asset references";
        public override bool Slow => true;
        public override string Description =>
            "Text scan of every shipping .unity/.prefab/.asset/.mat under Assets: a missing script = FAIL (component silently gone in the build), " +
            "a GUID that resolves to nothing = WARN (null field at runtime). Reads files on disk: save scenes first.";

        public override void Run(ReleaseAuditContext ctx)
        {
            var files = ctx.Session.ShippingDependencies
                .Where(p => p.StartsWith("Assets/") && (p.EndsWith(".unity") || p.EndsWith(".prefab") || p.EndsWith(".asset") || p.EndsWith(".mat")))
                .ToList();
            var known = new Dictionary<string, bool>();
            bool Exists(string guid)
            {
                if (guid.StartsWith("0000000000000000")) return true; // built-in resources
                if (!known.TryGetValue(guid, out bool ok)) known[guid] = ok = !string.IsNullOrEmpty(AssetDatabase.GUIDToAssetPath(guid));
                return ok;
            }

            var missingScripts = new List<(string file, int count)>();
            var missingRefs = new List<(string file, string field)>();
            foreach (string file in files)
            {
                string text;
                try { text = File.ReadAllText(file); }
                catch (IOException) { continue; }
                if (!text.StartsWith("%YAML")) continue; // binary-serialized asset
                int scripts = ScriptRef.Matches(text).Count(m => !Exists(m.Groups[1].Value));
                if (scripts > 0) missingScripts.Add((file, scripts));
                // Fast path: the field-name regex is slower, run it only on files that have a dangling non-script GUID.
                int dangling = AnyRef.Matches(text).Select(m => m.Groups[1].Value).Distinct().Count(g => !Exists(g));
                if (dangling <= scripts) continue;
                foreach (Match m in FieldRef.Matches(text))
                {
                    string field = m.Groups[1].Success ? m.Groups[1].Value : "(list item)";
                    if (field != "m_Script" && !Exists(m.Groups[2].Value)) missingRefs.Add((file, field));
                }
            }
            missingRefs = missingRefs.Distinct().ToList();
            // Materials: hidden HDRP-era sub-assets (MaterialExternalReferences) whose script is gone; no component is lost.
            var matLeftovers = missingScripts.Where(x => x.file.EndsWith(".mat")).ToList();
            ctx.Each(AuditSeverity.Fail, missingScripts.Except(matLeftovers).ToList(), x => $"{x.count} missing script(s) in {Path.GetFileName(x.file)}", x => x.file);
            if (matLeftovers.Count > 0)
            {
                var paths = matLeftovers.Select(x => x.file).ToList();
                ctx.Warn($"{paths.Count} material(s) carry a dead hidden sub-asset (HDRP-era AssetVersion, editor-only, harmless): strip them",
                    null, new AuditFix("Strip all", () => StripDeadSubAssets(paths, Exists)));
                ctx.Each(AuditSeverity.Warn, matLeftovers, x => "Dead HDRP sub-asset in " + Path.GetFileName(x.file), x => x.file);
            }
            var harmless = missingRefs.Where(x => Harmless.ContainsKey(x.field)).ToList();
            ctx.Each(AuditSeverity.Warn, missingRefs.Except(harmless).ToList(),
                x => $"{Path.GetFileName(x.file)}: field '{x.field}' points to a deleted asset -> null at runtime. Ping, find the field, assign or clear it.", x => x.file);
            ctx.Each(AuditSeverity.Info, harmless, x => $"{Path.GetFileName(x.file)}: '{x.field}' points to a deleted asset. Nothing to do: {Harmless[x.field]}", x => x.file);
            ctx.Pass($"{files.Count} shipping files scanned");
        }

        /// <summary>
        /// Removes hidden, GameObject-less MonoBehaviour documents whose script no longer exists (e.g. HDRP AssetVersion
        /// inside materials) when nothing else in the file points at them, then reimports.
        /// </summary>
        internal static string StripDeadSubAssets(IReadOnlyList<string> files, System.Func<string, bool> scriptExists)
        {
            var head = new Regex(@"^--- !u!114 &(-?\d+)[^\n]*\n", RegexOptions.Multiline);
            int removed = 0, touched = 0;
            foreach (string file in files)
            {
                string text = File.ReadAllText(file);
                var heads = head.Matches(text).Cast<Match>().ToList();
                var cuts = new List<(int start, int end)>();
                foreach (Match h in heads)
                {
                    int next = text.IndexOf("\n--- !u!", h.Index + h.Length, System.StringComparison.Ordinal);
                    int end = next < 0 ? text.Length : next + 1;
                    string doc = text.Substring(h.Index, end - h.Index);
                    var script = ScriptRef.Match(doc);
                    if (!script.Success || scriptExists(script.Groups[1].Value)) continue;
                    if (!doc.Contains("m_GameObject: {fileID: 0}") || !doc.Contains("m_ObjectHideFlags: 11")) continue;
                    string id = h.Groups[1].Value;
                    if (Regex.Matches(text, @"fileID: " + Regex.Escape(id) + @"\b").Count > 0) continue; // still referenced
                    cuts.Add((h.Index, end));
                }
                if (cuts.Count == 0) continue;
                for (int i = cuts.Count - 1; i >= 0; i--) text = text.Remove(cuts[i].start, cuts[i].end - cuts[i].start);
                File.WriteAllText(file, text);
                AssetDatabase.ImportAsset(file, ImportAssetOptions.ForceUpdate);
                removed += cuts.Count;
                touched++;
            }
            return $"removed {removed} dead sub-asset(s) from {touched} file(s)";
        }
    }

    /// <summary>NGO network prefab lists: no null entries, no Editor-only prefabs, every entry a NetworkObject.</summary>
    internal sealed class NetworkPrefabsCheck : ReleaseCheck
    {
        public override string Category => "Content";
        public override string Name => "Network prefab lists";
        public override int Order => 10;
        public override string Description =>
            "Null or non-NetworkObject entries break spawning for clients; /Editor/ prefabs must not be listed (NetworkPrefabsListHygiene strips them on build).";

        public override void Run(ReleaseAuditContext ctx)
        {
            int total = 0;
            foreach (string guid in AssetDatabase.FindAssets("t:NetworkPrefabsList"))
            {
                string listPath = AssetDatabase.GUIDToAssetPath(guid);
                var list = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(listPath);
                if (list == null) continue;
                var seen = new HashSet<UnityEngine.GameObject>();
                foreach (var np in list.PrefabList)
                {
                    total++;
                    if (np == null || np.Prefab == null) { ctx.Fail($"{list.name}: null entry", listPath); continue; }
                    string p = AssetDatabase.GetAssetPath(np.Prefab);
                    if (!seen.Add(np.Prefab)) ctx.Warn($"{list.name}: duplicate {np.Prefab.name}", listPath);
                    if (p.Contains("/Editor/")) ctx.Warn($"{list.name}: editor-only prefab listed: {np.Prefab.name}", p);
                    if (!np.Prefab.TryGetComponent<NetworkObject>(out _)) ctx.Fail($"{list.name}: {np.Prefab.name} has no NetworkObject", p);
                }
            }
            ctx.Pass($"{total} network prefab entries");
        }
    }

    /// <summary>Game.unity instances of key prefabs must not carry overrides the prefab doesn't have (AgentScripts/prefab_drift.py).</summary>
    internal sealed class PrefabDriftCheck : ReleaseCheck
    {
        public override string Category => "Content";
        public override string Name => "Scene prefab drift (Locomotive, RunSystems)";
        public override int Order => 20;
        public override string Description =>
            "Scene overrides on key network prefabs beat the prefab values and diverge between builders and the scene. " +
            "Fix in the Inspector: Overrides > Apply All (keep) or Revert All (drop), save the scene.";

        public override void Run(ReleaseAuditContext ctx)
        {
            string output = ReleaseAuditUtil.RunProcess("python", "-I AgentScripts/prefab_drift.py", out int code, out string err);
            if (output == null) { ctx.Warn("Could not run prefab_drift.py: " + err); return; }
            var lines = output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            if (code == 0) { ctx.Pass(lines.LastOrDefault() ?? "No drift"); return; }
            var detail = lines.Where(l => l.StartsWith("-")).ToList();
            if (detail.Count == 0) detail = lines.Take(5).ToList();
            ctx.Each(code == 3 ? AuditSeverity.Fail : AuditSeverity.Warn, detail, l => l.TrimStart('-', ' '), _ => "Assets/_AlexAvgurenok/Scenes/Game.unity");
        }
    }
}
