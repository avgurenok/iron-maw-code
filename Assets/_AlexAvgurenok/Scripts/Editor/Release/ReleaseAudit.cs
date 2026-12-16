using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using Debug = UnityEngine.Debug;

namespace Avgurenok.Editor.Release
{
    /// <summary>Result of one check in one run.</summary>
    public sealed class ReleaseCheckResult
    {
        public ReleaseCheck Check;
        public List<AuditFinding> Findings = new();
        public double Seconds;
        public AuditSeverity Worst => Findings.Count == 0 ? AuditSeverity.Pass : Findings.Max(f => f.Severity);
        public int Count(AuditSeverity s) => Findings.Count(f => f.Severity == s);
    }

    /// <summary>
    /// Release readiness audit: runs every <see cref="ReleaseCheck"/> in the editor assemblies and writes
    /// Temp/ReleaseAuditReport.txt. UI: IRON MAW/Release/Release Audit (ReleaseAuditWindow).
    /// Agent: bash AgentScripts/releaseaudit.sh [list | quick | category or check names...].
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class ReleaseAudit
    {
        public const string ReportPath = "Temp/ReleaseAuditReport.txt";

        /// <summary>Categories in report order; unknown ones follow alphabetically.</summary>
        public static readonly string[] CategoryOrder = { "Git", "Build", "Audio", "Shaders", "Content", "Localization", "Code" };

        public static List<ReleaseCheck> CreateChecks()
        {
            var list = new List<ReleaseCheck>();
            foreach (Type t in TypeCache.GetTypesDerivedFrom<ReleaseCheck>())
            {
                if (t.IsAbstract || t.GetConstructor(Type.EmptyTypes) == null) continue;
                try { list.Add((ReleaseCheck)Activator.CreateInstance(t)); }
                catch (Exception e) { Debug.LogException(new Exception($"[ReleaseAudit] cannot create check {t.FullName}", e)); }
            }
            return list.OrderBy(c => CategoryRank(c.Category)).ThenBy(c => c.Category, StringComparer.Ordinal)
                .ThenBy(c => c.Order).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();
        }

        public static int CategoryRank(string category)
        {
            int i = Array.IndexOf(CategoryOrder, category);
            return i < 0 ? CategoryOrder.Length : i;
        }

        /// <summary>Runs the checks in order with a cancelable progress bar; one session shares the build walk.</summary>
        public static List<ReleaseCheckResult> Run(IReadOnlyList<ReleaseCheck> checks, ReleaseAuditSession session = null)
        {
            session ??= new ReleaseAuditSession();
            var results = new List<ReleaseCheckResult>(checks.Count);
            try
            {
                for (int i = 0; i < checks.Count; i++)
                {
                    ReleaseCheck c = checks[i];
                    if (EditorUtility.DisplayCancelableProgressBar("Release Audit", $"{c.Category}: {c.Name}", (float)i / checks.Count))
                    {
                        Debug.LogWarning("[ReleaseAudit] canceled by the user");
                        break;
                    }
                    results.Add(RunOne(c, session));
                }
            }
            finally { EditorUtility.ClearProgressBar(); }
            return results;
        }

        public static ReleaseCheckResult RunOne(ReleaseCheck check, ReleaseAuditSession session)
        {
            var ctx = new ReleaseAuditContext(session);
            var watch = Stopwatch.StartNew();
            try { check.Run(ctx); }
            catch (Exception e)
            {
                Debug.LogException(new Exception($"[ReleaseAudit] check '{check.Category}/{check.Name}' threw", e));
                ctx.Fail($"Check threw {e.GetType().Name}: {e.Message}");
            }
            if (ctx.Findings.Count == 0) ctx.Pass("OK");
            return new ReleaseCheckResult { Check = check, Findings = ctx.Findings, Seconds = watch.Elapsed.TotalSeconds };
        }

        public static string Label(AuditSeverity s) => s switch
        {
            AuditSeverity.Pass => "PASS",
            AuditSeverity.Info => "INFO",
            AuditSeverity.Warn => "WARN",
            _ => "FAIL",
        };

        /// <summary>Full text report (every finding).</summary>
        public static string FormatReport(IReadOnlyList<ReleaseCheckResult> results)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"IRON MAW release audit {DateTime.Now:yyyy-MM-dd HH:mm}  |  {Summary(results)}");
            string category = null;
            foreach (var r in results)
            {
                if (r.Check.Category != category)
                {
                    category = r.Check.Category;
                    sb.AppendLine().AppendLine($"=== {category}");
                }
                sb.AppendLine($"{Label(r.Worst)} {r.Check.Name}  ({r.Seconds:0.0}s)");
                foreach (var f in r.Findings.OrderByDescending(f => f.Severity))
                {
                    if (f.Severity == AuditSeverity.Pass && r.Findings.Count == 1 && f.Message == "OK") continue;
                    sb.Append("    ").Append(Label(f.Severity)).Append(' ').Append(f.Message);
                    if (!string.IsNullOrEmpty(f.AssetPath)) sb.Append("  [").Append(f.AssetPath).Append(']');
                    if (f.Fix != null) sb.Append("  {fix: ").Append(f.Fix.Label).Append('}');
                    sb.AppendLine();
                }
            }
            return sb.ToString();
        }

        public static string Summary(IReadOnlyList<ReleaseCheckResult> results)
        {
            int fail = results.Count(r => r.Worst == AuditSeverity.Fail);
            int warn = results.Count(r => r.Worst == AuditSeverity.Warn);
            int ok = results.Count - fail - warn;
            return $"{results.Count} checks: {fail} FAIL, {warn} WARN, {ok} ok" + (fail > 0 ? "  -> NOT READY" : warn > 0 ? "  -> review warnings" : "  -> READY");
        }

        public static void WriteReport(IReadOnlyList<ReleaseCheckResult> results)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ReportPath)!);
                File.WriteAllText(ReportPath, FormatReport(results));
            }
            catch (Exception e) { Debug.LogException(new Exception($"[ReleaseAudit] cannot write {ReportPath}", e)); }
        }

        /// <summary>
        /// Agent entry (AgentScripts/releaseaudit.sh). Args are tab-separated: empty = all, "quick" = skip slow checks,
        /// "list" = names only, "fix" = apply every offered fix of the filtered checks,
        /// other words filter by category or check name (case-insensitive substring).
        /// Output: one line per check, non-pass findings capped per check; full text in <see cref="ReportPath"/>.
        /// </summary>
        public static string Cli(string args)
        {
            var words = (args ?? "").Split(new[] { '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim()).Where(w => w.Length > 0).ToList();
            var checks = CreateChecks();
            if (words.Remove("list"))
                return string.Join("\n", checks.Select(c => $"{c.Category}/{c.Name}{(c.Slow ? " (slow)" : "")}{(c.Mutates ? " (writes)" : "")}"));
            bool fix = words.Remove("fix");
            bool quick = words.Remove("quick");
            if (quick) checks.RemoveAll(c => c.Slow);
            if (words.Count > 0)
                checks.RemoveAll(c => !words.Any(w => c.Category.Equals(w, StringComparison.OrdinalIgnoreCase)
                                                      || c.Name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0));
            if (checks.Count == 0) return "No checks match. Use 'list'.";
            if (fix && words.Count == 0) return "fix needs a category or check name (applies every offered fix of the matched checks).";

            var results = Run(checks);
            if (fix)
            {
                var log = new StringBuilder();
                foreach (var r in results)
                foreach (var f in r.Findings.Where(f => f.Fix != null))
                {
                    try { log.AppendLine($"FIX {r.Check.Name} / {f.Fix.Label}: {f.Fix.Apply()}"); }
                    catch (Exception e)
                    {
                        Debug.LogException(new Exception($"[ReleaseAudit] fix '{f.Fix.Label}' on {r.Check.Name} threw", e));
                        log.AppendLine($"FIX {r.Check.Name} / {f.Fix.Label}: THREW {e.Message}");
                    }
                }
                if (log.Length == 0) log.AppendLine("No fixes offered.");
                return log.Append("Rerun without 'fix' to verify.").ToString();
            }
            WriteReport(results);
            const int perCheck = 6;
            var sb = new StringBuilder();
            foreach (var r in results)
            {
                sb.AppendLine($"{Label(r.Worst)} {r.Check.Category}/{r.Check.Name} ({r.Seconds:0.0}s)");
                var bad = r.Findings.Where(f => f.Severity >= AuditSeverity.Warn).OrderByDescending(f => f.Severity).ToList();
                foreach (var f in bad.Take(perCheck))
                    sb.AppendLine($"    {Label(f.Severity)} {Trim(f.Message, 220)}{(f.AssetPath != null ? "  [" + f.AssetPath + "]" : "")}");
                if (bad.Count > perCheck) sb.AppendLine($"    ... {bad.Count - perCheck} more in {ReportPath}");
            }
            sb.AppendLine(Summary(results)).Append("Report: ").Append(ReportPath);
            return sb.ToString();
        }

        private static string Trim(string s, int max) => s.Length <= max ? s : s.Substring(0, max) + "...";
    }
}
