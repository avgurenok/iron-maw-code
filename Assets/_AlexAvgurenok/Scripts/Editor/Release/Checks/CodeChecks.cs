using System;
using System.IO;
using System.Linq;
using UnityEditor.Build.Reporting;
using UnityEditorInternal;

namespace Avgurenok.Editor.Release.Checks
{
    /// <summary>DEVELOPMENT_BUILD gates are false in the itch build; DevBuild.IsEnabled is the project switch (code_health debt UAC0009).</summary>
    internal sealed class DevelopmentBuildSymbolCheck : ReleaseCheck
    {
        public override string Category => "Code";
        public override string Name => "DEVELOPMENT_BUILD usage";
        public override string Description =>
            "Code behind #if DEVELOPMENT_BUILD vanishes from the Release build, which can hide dev tools or change behavior vs Play Mode. " +
            "Known debt: decide per site whether DevBuild.IsEnabled is meant (never enable cheats blindly).";

        public override void Run(ReleaseAuditContext ctx)
        {
            var hits = ReleaseAuditUtil.RuntimeScripts()
                .Where(f => !f.EndsWith("/DevBuild.cs") && File.ReadAllText(f).Contains("DEVELOPMENT_BUILD")) // DevBuild is the switch itself
                .ToList();
            if (hits.Count == 0) { ctx.Pass("No DEVELOPMENT_BUILD gates"); return; }
            ctx.Each(AuditSeverity.Info, hits, f => "DEVELOPMENT_BUILD gate: " + Path.GetFileName(f), f => f);
        }
    }

    /// <summary>Reads Library/LastBuild.buildreport: was the last Web build a success, how big, any music inside.</summary>
    internal sealed class LastBuildReportCheck : ReleaseCheck
    {
        private const string MusicFolder = "Assets/_AlexAvgurenok/Audio/Music/";
        public override string Category => "Build";
        public override string Name => "Last build report";
        public override int Order => 60;
        public override string Description =>
            "After the Release build: result, platform, development flag, packed size, music inside .data (must be 0). " +
            "Build: bash AgentScripts/runjob.sh AgentScripts/WebTemplateBuild.cs WebTemplateBuild.RunRelease 2400 -> Builds/Release_latest.";

        public override void Run(ReleaseAuditContext ctx)
        {
            const string path = "Library/LastBuild.buildreport";
            if (!File.Exists(path)) { ctx.Info("No build report yet (build first, then rerun this check)"); return; }
            var report = InternalEditorUtility.LoadSerializedFileAndForget(path).OfType<BuildReport>().FirstOrDefault();
            if (report == null) { ctx.Warn("Build report unreadable"); return; }
            var s = report.summary;
            DateTime ended = s.buildEndedAt.ToLocalTime();
            ctx.Info($"Last build: {s.platform} {s.result} at {ended:yyyy-MM-dd HH:mm}, output {ReleaseAuditUtil.Mb((long)s.totalSize)}, {s.totalErrors} errors, {s.totalWarnings} warnings, to {s.outputPath}");
            if (s.result != BuildResult.Succeeded) ctx.Warn($"Last build did not succeed ({s.result})");
            if ((s.options & UnityEditor.BuildOptions.Development) != 0) ctx.Warn("Last build was a Development build (DEBUG profile), not the itch Release");

            long packed = 0, music = 0;
            foreach (var pack in report.packedAssets)
            foreach (var a in pack.contents)
            {
                packed += (long)a.packedSize;
                if (a.sourceAssetPath != null && a.sourceAssetPath.StartsWith(MusicFolder)) music += (long)a.packedSize;
            }
            ctx.Info($"Packed .data (uncompressed): {ReleaseAuditUtil.Mb(packed)}");
            if (music > 0) ctx.Fail($"Music inside .data of the last build: {ReleaseAuditUtil.Mb(music)} (a direct AudioClip reference)");

            string head = ReleaseAuditUtil.Git("log -1 --format=%cI", out _)?.Trim();
            if (DateTime.TryParse(head, out DateTime commit) && commit > ended)
                ctx.Info($"Commits after this build (last {commit:yyyy-MM-dd HH:mm}): rebuild before uploading");
        }
    }
}
