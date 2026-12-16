using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avgurenok.Boot.Cheats;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.Build.Player;
using UnityEditor.Build.Profile;
using UnityEngine;

namespace Avgurenok.Editor.Release.Checks
{
    /// <summary>Release Web profile = the itch upload: fields from the profile YAML (only the ACTIVE profile is readable via PlayerSettings).</summary>
    internal sealed class ReleaseProfileCheck : ReleaseCheck
    {
        public const string ReleaseProfile = "Assets/Settings/Build Profiles/Web - Desktop - Release.asset";
        public const string DebugProfile = "Assets/Settings/Build Profiles/Web - Desktop - DEBUG.asset";

        public override string Category => "Build";
        public override string Name => "Release Web profile settings";
        public override string Description =>
            "Web - Desktop - Release: not Development, template PROJECT:IronMaw, full exceptions with stack traces, external debug symbols " +
            "(Sentry), Brotli, IL2CPP Master, stripping Medium, run in background. Version shown for the itch upload.";

        public override void Run(ReleaseAuditContext ctx)
        {
            if (!File.Exists(ReleaseProfile)) { ctx.Fail("Release profile missing", ReleaseProfile); return; }
            string y = File.ReadAllText(ReleaseProfile);
            ctx.Info($"Version (bundleVersion): '{ReleaseAuditUtil.YamlValue(y, "bundleVersion")}' - bump it before the itch upload if this is a new build.", ReleaseProfile);

            Expect(ctx, y, "m_Development", "0", "Development build is on: slow, big, dev cheats and flags enabled");
            Expect(ctx, y, "webGLTemplate", "PROJECT:IronMaw", "Wrong WebGL template: canvas/fullscreen/context menu fixes are lost (IRON MAW/Build/Apply Web Multiplayer Settings)");
            Expect(ctx, y, "webGLExceptionSupport", "3", "Exceptions are not FullWithStacktrace: Sentry gets no stacks");
            Expect(ctx, y, "webGLDebugSymbols", "1", "Debug symbols are not External (embedded costs +3.3 MB, off loses Sentry symbolication)");
            Expect(ctx, y, "webGLCompressionFormat", "0", "Compression is not Brotli: bigger download on itch");
            Expect(ctx, y, "runInBackground", "1", "Run In Background off: a host in a background tab freezes the crew");
            ExpectPlatform(ctx, y, "il2cppCompilerConfiguration", "2", "IL2CPP configuration for WebGL is not Master");
            ExpectPlatform(ctx, y, "managedStrippingLevel", "2", "Managed stripping for WebGL is not Medium");

            if (File.Exists(DebugProfile))
            {
                string d = File.ReadAllText(DebugProfile);
                if (ReleaseAuditUtil.YamlValue(d, "m_Development") != "1") ctx.Warn("DEBUG profile is not a Development build", DebugProfile);
                if (ReleaseAuditUtil.YamlValue(d, "bundleVersion") != ReleaseAuditUtil.YamlValue(y, "bundleVersion"))
                    ctx.Info($"DEBUG profile version differs: '{ReleaseAuditUtil.YamlValue(d, "bundleVersion")}'", DebugProfile);
            }
            else ctx.Warn("DEBUG profile missing (needed for shader warmup recording runs)", DebugProfile);

            var active = BuildProfile.GetActiveBuildProfile();
            ctx.Info("Active build profile: " + (active != null ? AssetDatabase.GetAssetPath(active) : "(platform default, no profile)"));
        }

        private static void Expect(ReleaseAuditContext ctx, string yaml, string key, string want, string problem)
        {
            string v = ReleaseAuditUtil.YamlValue(yaml, key);
            if (v == null) ctx.Warn($"{key} not found in the profile YAML (Unity format change?)", ReleaseProfile);
            else if (v != want) ctx.Fail($"{problem} ({key} = {v}, want {want})", ReleaseProfile);
        }

        private static void ExpectPlatform(ReleaseAuditContext ctx, string yaml, string map, string want, string problem)
        {
            string v = ReleaseAuditUtil.YamlPlatformValue(yaml, map, "WebGL");
            if (v != want) ctx.Fail($"{problem} ({map}.WebGL = {v ?? "unset"}, want {want})", ReleaseProfile);
        }
    }

    /// <summary>Every PreloadedSettings asset must be in Preloaded Assets of both Web profiles and ProjectSettings, else the build silently uses class defaults.</summary>
    internal sealed class PreloadedSettingsCheck : ReleaseCheck
    {
        public override string Category => "Build";
        public override string Name => "Preloaded settings assets";
        public override int Order => 10;
        public override string Description =>
            "Each PreloadedSettings<T> asset (AudioTuning, CheatSettings, Analytics...) must be in Preloaded Assets of both Web profiles " +
            "and of ProjectSettings; missing = LogError at runtime and class defaults. Fix: AgentScripts/AddPreloadedSettings.cs pattern.";

        public override void Run(ReleaseAuditContext ctx)
        {
            var wanted = new List<(string path, string guid)>();
            foreach (string guid in AssetDatabase.FindAssets("t:ScriptableObject", new[] { "Assets/_AlexAvgurenok" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                Type t = AssetDatabase.GetMainAssetTypeAtPath(path);
                if (t != null && IsPreloadedSettings(t)) wanted.Add((path, guid));
            }
            if (wanted.Count == 0) { ctx.Warn("No PreloadedSettings assets found (search broken?)"); return; }

            var sources = new List<(string label, string file, string key)>
            {
                ("Release profile", ReleaseProfileCheck.ReleaseProfile, "preloadedAssets"),
                ("DEBUG profile", ReleaseProfileCheck.DebugProfile, "preloadedAssets"),
                ("ProjectSettings", "ProjectSettings/ProjectSettings.asset", "preloadedAssets"),
            };
            foreach (var (label, file, key) in sources)
            {
                if (!File.Exists(file)) continue;
                var have = new HashSet<string>(ReleaseAuditUtil.YamlGuidList(File.ReadAllText(file), key));
                var missing = wanted.Where(w => !have.Contains(w.guid)).ToList();
                if (missing.Count == 0) continue;
                ctx.Each(label == "Release profile" ? AuditSeverity.Fail : AuditSeverity.Warn, missing,
                    m => $"{label}: Preloaded Assets lacks {Path.GetFileName(m.path)}", m => m.path);
            }
            ctx.Pass($"{wanted.Count} PreloadedSettings assets checked");
        }

        private static bool IsPreloadedSettings(Type t)
        {
            for (Type b = t.BaseType; b != null; b = b.BaseType)
                if (b.IsGenericType && b.GetGenericTypeDefinition().Name.StartsWith("PreloadedSettings", StringComparison.Ordinal)) return true;
            return false;
        }
    }

    /// <summary>Release cheats switch: on = every playtester has the cheat console.</summary>
    internal sealed class CheatsInReleaseCheck : ReleaseCheck
    {
        private const string Asset = "Assets/_AlexAvgurenok/Settings/Dev/CheatSettings.asset";
        public override string Category => "Build";
        public override string Name => "Cheats in release builds";
        public override int Order => 20;
        public override string Description => "CheatSettings._allowInReleaseBuilds = cheat console in the itch build. Fine for a closed test, never for a public one.";

        public override void Run(ReleaseAuditContext ctx)
        {
            var so = AssetDatabase.LoadAssetAtPath<CheatSettingsSO>(Asset);
            if (so == null) { ctx.Fail("CheatSettings asset missing", Asset); return; }
            if (so.AllowInReleaseBuilds)
                ctx.Warn("Cheats are ENABLED in release builds: every playtester can open the cheat console. OK only for a closed test.", Asset,
                    new AuditFix("Disable", () =>
                    {
                        var s = new SerializedObject(so);
                        s.FindProperty("_allowInReleaseBuilds").boolValue = false;
                        s.ApplyModifiedPropertiesWithoutUndo();
                        AssetDatabase.SaveAssetIfDirty(so);
                        return "cheats disabled in release";
                    }));
            else ctx.Pass("Cheats disabled in release builds");
        }
    }

    /// <summary>Leftovers of failed or profiling builds that would ship or confuse the next build.</summary>
    internal sealed class BuildLeftoversCheck : ReleaseCheck
    {
        public override string Category => "Build";
        public override string Name => "Build leftovers";
        public override int Order => 30;
        public override string Description => "A failed build leaves Assets/netcode-build-assets-temp and Resources/PerformanceTestRun*.json; both must go before the next build.";

        public override void Run(ReleaseAuditContext ctx)
        {
            const string temp = "Assets/netcode-build-assets-temp";
            if (AssetDatabase.IsValidFolder(temp) || Directory.Exists(temp))
                ctx.Warn("Netcode temp folder from a failed build", temp, new AuditFix("Delete", () => AssetDatabase.DeleteAsset(temp) ? "deleted" : "delete failed"));
            foreach (string guid in AssetDatabase.FindAssets("PerformanceTestRun"))
            {
                string p = AssetDatabase.GUIDToAssetPath(guid);
                if (!p.Contains("/Resources/")) continue;
                ctx.Warn("Performance test leftover inside Resources (ships in the build)", p,
                    new AuditFix("Delete", () => AssetDatabase.DeleteAsset(p) ? "deleted" : "delete failed"));
            }
        }
    }

    /// <summary>Addressables are built with the player (music + GameSfx bank live there).</summary>
    internal sealed class AddressablesSetupCheck : ReleaseCheck
    {
        public override string Category => "Build";
        public override string Name => "Addressables setup";
        public override int Order => 40;
        public override string Description => "Music tracks and the GameSfx bank are Addressables built with the player; missing groups or entries = silent game.";

        public override void Run(ReleaseAuditContext ctx)
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            if (settings == null) { ctx.Fail("No Addressable settings"); return; }
            if (settings.BuildAddressablesWithPlayerBuild == AddressableAssetSettings.PlayerBuildOption.DoNotBuildWithPlayer)
                ctx.Fail("Addressables are NOT built with the player: the build ships stale or no bundles");
            foreach (string name in new[] { "Music", "GameSfx" })
            {
                var g = settings.FindGroup(name);
                if (g == null) ctx.Fail($"Addressable group '{name}' missing (IRON MAW/Audio/Setup Music Addressables or Rebuild Audio Banks)");
                else if (g.entries.Count == 0) ctx.Fail($"Addressable group '{name}' is empty");
                else ctx.Pass($"{name}: {g.entries.Count} entries");
            }
            foreach (var g in settings.groups)
            {
                if (g == null) { ctx.Warn("Null group in Addressable settings (deleted group asset)"); continue; }
                foreach (var e in g.entries)
                    if (string.IsNullOrEmpty(e.AssetPath) || (!File.Exists(e.AssetPath) && !AssetDatabase.IsValidFolder(e.AssetPath)))
                        ctx.Fail($"Group {g.Name}: entry {e.guid} points to a missing asset");
            }
        }
    }

    /// <summary>Compiles player scripts for WebGL: editor-only APIs pass the editor compile but break the build.</summary>
    internal sealed class PlayerCompileCheck : ReleaseCheck
    {
        public override string Category => "Build";
        public override string Name => "WebGL player script compile";
        public override int Order => 50;
        public override bool Slow => true;
        public override string Description => "Compiles all player assemblies for WebGL without building (~1 min). Catches editor-only APIs in runtime code before a 20 min build fails.";

        public override void Run(ReleaseAuditContext ctx)
        {
            var errors = new List<string>();
            void OnLog(string msg, string stack, LogType type)
            {
                if (type == LogType.Error && msg.Contains("error CS")) errors.Add(msg.Split('\n')[0]);
            }
            Application.logMessageReceived += OnLog;
            ScriptCompilationResult result;
            try
            {
                var settings = new ScriptCompilationSettings { group = BuildTargetGroup.WebGL, target = BuildTarget.WebGL, options = ScriptCompilationOptions.None };
                result = PlayerBuildInterface.CompilePlayerScripts(settings, Path.Combine(Path.GetTempPath(), "IronMawPlayerCompileCheck"));
            }
            finally { Application.logMessageReceived -= OnLog; }

            if (errors.Count > 0) ctx.Each(AuditSeverity.Fail, errors, e => e);
            else if (result.assemblies == null || result.assemblies.Count == 0) ctx.Fail("Player compile produced no assemblies (see the console)");
            else ctx.Pass($"{result.assemblies.Count} assemblies compiled for WebGL");

            // The compile uses the ACTIVE profile's defines: only a Release-active run proves the itch build compiles.
            var active = BuildProfile.GetActiveBuildProfile();
            string activePath = active != null ? AssetDatabase.GetAssetPath(active) : "(none)";
            if (activePath != ReleaseProfileCheck.ReleaseProfile)
                ctx.Warn($"Compiled with the active profile {System.IO.Path.GetFileNameWithoutExtension(activePath)}, not Release: switch to Release and rerun to prove the itch build compiles.");
        }
    }
}
