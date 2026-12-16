using System.Linq;

namespace Avgurenok.Editor.Release.Checks
{
    /// <summary>What goes into the build must be committed (backups and reproducible builds); build dirt must not be.</summary>
    internal sealed class GitWorkingTreeCheck : ReleaseCheck
    {
        // Files every build or Play session dirties: restore them, don't commit (project_iron_maw_web_build).
        [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
        private static readonly string[] BuildDirt =
        {
            "Assets/Settings/Build Profiles/",
            "Assets/_AlexAvgurenok/Settings/URP/UniversalRenderPipelineGlobalSettings.asset",
            "Assets/_AlexAvgurenok/Settings/Dev/DevLaunchSettings.asset",
        };

        public override string Category => "Git";
        public override string Name => "Uncommitted changes";
        public override string Description =>
            "Uncommitted assets/code go into the build but not into history. Build dirt (profile preloaded list, URP global settings rids, " +
            "DevLaunchSettings) must be restored with git checkout instead of committed.";

        public override void Run(ReleaseAuditContext ctx)
        {
            var status = ReleaseAuditUtil.GitStatus("Assets ProjectSettings Packages", out string error);
            if (error != null) { ctx.Warn(error); return; }
            if (status.Count == 0) { ctx.Pass("Working tree clean"); return; }

            var dirt = status.Where(s => BuildDirt.Any(d => s.path.StartsWith(d, System.StringComparison.Ordinal))).ToList();
            var real = status.Except(dirt).Where(s => !s.path.EndsWith(".meta") || !status.Any(o => o.path.TrimEnd('/') + ".meta" == s.path)).ToList();
            if (real.Count > 0)
                ctx.Each(AuditSeverity.Warn, real, s => $"{s.code.Trim()} {s.path}", s => s.path.EndsWith("/") ? null : s.path.EndsWith(".meta") ? s.path.Substring(0, s.path.Length - 5) : s.path, 25);
            if (dirt.Count > 0)
                ctx.Each(AuditSeverity.Info, dirt, s => $"build dirt, restore with git checkout (don't commit unless intended): {s.path}");
        }
    }
}
