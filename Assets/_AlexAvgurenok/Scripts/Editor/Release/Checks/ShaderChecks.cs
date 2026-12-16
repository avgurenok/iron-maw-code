using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor.Release.Checks
{
    /// <summary>
    /// Regenerates the Web shader warmup collections (ShaderWarmupBuilder.Build) and reads its report: shaders that were never
    /// recorded in a DEBUG web run freeze the browser on first sight.
    /// </summary>
    internal sealed class ShaderWarmupCheck : ReleaseCheck
    {
        private const string ReportPath = "Temp/ShaderWarmupReport.txt";
        public override string Category => "Shaders";
        public override string Name => "Web shader warmup collections";
        public override bool Mutates => true;
        public override bool Slow => true;
        public override string Description =>
            "Runs Build Collections and parses Temp/ShaderWarmupReport.txt. Never-recorded / generalized shaders need a DEBUG web cold run " +
            "(build DEBUG, Tools/WebGL/serve_chrome_cold.bat, menu -> dispatch -> 2-3 min, then Import Web Logs + rerun). " +
            "Changed .graphicsstate files must be committed.";

        public override void Run(ReleaseAuditContext ctx)
        {
            string summary = ShaderWarmupBuilder.Build();
            if (!File.Exists(ReportPath)) { ctx.Fail("Warmup build wrote no report: " + summary); return; }
            string[] lines = File.ReadAllLines(ReportPath);

            bool debugRunNeeded = false;
            for (int i = 0; i < lines.Length; i++)
            {
                string l = lines[i];
                if (l.StartsWith("records ") || l.StartsWith("LIGHT ")) ctx.Info(l);
                else if (l.StartsWith("Never recorded, warmed with always-on globals"))
                {
                    debugRunNeeded = true;
                    ctx.Warn(l);
                }
                else if (l.StartsWith("STALE")) ctx.Info(l);
                else if (l.StartsWith("MISSING")) ctx.Warn(l);
                else if (l.StartsWith("DROPPED")) ctx.Warn(l);
                else if (l.StartsWith("Shaders of shipping materials never recorded"))
                {
                    for (int j = i + 1; j < lines.Length && lines[j].StartsWith("  "); j++)
                    {
                        debugRunNeeded = true;
                        ctx.Warn("Not warmed (never recorded): " + lines[j].Trim());
                    }
                }
            }
            if (debugRunNeeded)
                ctx.Warn("A DEBUG web cold run is needed to record the shaders above (see the description), then Import Web Logs + Build Collections.");

            var changed = ReleaseAuditUtil.GitStatus(ShaderWarmupBuilder.Folder, out string gitError);
            if (gitError != null) ctx.Warn(gitError);
            foreach (var (code, path) in changed)
                ctx.Warn($"Warmup data changed ({code.Trim()}): commit it with the release", path);
            if (!debugRunNeeded && changed.Count == 0) ctx.Pass("Collections up to date, every shipping shader recorded. " + summary);
        }
    }

    /// <summary>Materials that ship: broken shaders, compile errors, stock URP shaders (= new unwarmed Web variants).</summary>
    internal sealed class ShippingMaterialsCheck : ReleaseCheck
    {
        public override string Category => "Shaders";
        public override string Name => "Shipping materials";
        public override int Order => 10;
        public override string Description =>
            "Every material reachable from the build: missing shader or error shader = FAIL (pink in the build); shader with compile errors = FAIL; " +
            "stock URP shader = WARN (an extra shader in the build; convert with PSXMaterialConverter).";

        public override void Run(ReleaseAuditContext ctx)
        {
            var materials = ShaderWarmupBuilder.CollectShippingMaterials(out int roots);
            var broken = new List<Material>();
            var errored = new HashSet<Shader>();
            var stock = new List<Material>();
            foreach (var m in materials)
            {
                Shader s = m.shader;
                if (s == null || s.name == "Hidden/InternalErrorShader") { broken.Add(m); continue; }
                if (ShaderUtil.ShaderHasError(s)) errored.Add(s);
                if (s.name.StartsWith("Universal Render Pipeline/") && !s.name.Contains("Particles")) stock.Add(m);
            }
            ctx.Each(AuditSeverity.Fail, broken, m => $"Material without a valid shader: {m.name}", m => AssetDatabase.GetAssetPath(m));
            ctx.Each(AuditSeverity.Fail, errored.ToList(), s => $"Shader has compile errors: {s.name}", s => AssetDatabase.GetAssetPath(s));
            ctx.Each(AuditSeverity.Warn, stock, m => $"Stock URP material ({m.shader.name}): {m.name}", m => AssetDatabase.GetAssetPath(m));
            ctx.Pass($"{materials.Count} shipping materials from {roots} roots");
        }
    }
}
