using System.IO;
using System.Linq;
using Avgurenok.Editor.Audio;
using UnityEditor;

namespace Avgurenok.Editor.Release.Checks
{
    /// <summary>Clips still on Unity's default import (Decompress + Vorbis q100 + Preserve): huge memory and download.</summary>
    internal sealed class AudioImportDefaultsCheck : ReleaseCheck
    {
        public override string Category => "Audio";
        public override string Name => "Import settings not left at Unity defaults";
        public override string Description =>
            "A new clip keeps Unity defaults (Decompress, Vorbis q100, stereo, native rate). Fix with a preset: " +
            "bash AgentScripts/audioimport.sh set <clip> preset=<name>, or IRON MAW/Audio/Audio Import.";

        public override void Run(ReleaseAuditContext ctx)
        {
            var list = AudioImportTool.Audit();
            if (list.Count == 0) { ctx.Pass("No clip on Unity default import settings"); return; }
            ctx.Each(AuditSeverity.Warn, list, p => "Unity default import: " + AudioImportTool.Short(p), p => p);
        }
    }

    /// <summary>Every clip needs the WebGL override (AAC 44.1k) with the same load type as desktop.</summary>
    internal sealed class AudioWebOverrideCheck : ReleaseCheck
    {
        public override string Category => "Audio";
        public override string Name => "WebGL import overrides";
        public override int Order => 10;
        public override string Description =>
            "Web plays AAC: each clip needs the WebGL override with desktop's load type and preload. " +
            "Fix: bash AgentScripts/audioimport.sh set <clip> platform=web fromdesktop=1.";

        public override void Run(ReleaseAuditContext ctx)
        {
            // Streaming is unsupported on Web: Addressable music is CompressedInMemory there on purpose.
            var list = AudioImportTool.WebAudit()
                .Where(x => !(x.problem == "load CompressedInMemory vs desktop Streaming" && x.path.Contains("/Audio/Music/")))
                .ToList();
            if (list.Count == 0) { ctx.Pass("All clips have a matching WebGL override"); return; }
            ctx.Each(AuditSeverity.Warn, list, x => $"{x.problem}: {AudioImportTool.Short(x.path)}", x => x.path);
        }
    }

    /// <summary>Rebuilds the menu/game audio banks like the build does; a FAIL here = the build fails too.</summary>
    internal sealed class AudioBanksCheck : ReleaseCheck
    {
        public override string Category => "Audio";
        public override string Name => "Audio banks (menu + GameSfx bundle)";
        public override int Order => 20;
        public override bool Mutates => true;
        public override string Description =>
            "Runs AudioBanksBuilder (same step as the build): FAIL when build content references AudioLibrary directly or a clip " +
            "sits both in .data and in the bundle. Rewritten banks must be committed.";

        public override void Run(ReleaseAuditContext ctx)
        {
            string r = AudioBanksBuilder.Run();
            if (r.StartsWith("FAIL")) ctx.Fail(r);
            else if (r.Contains("rewritten")) ctx.Warn("Banks were stale and got rewritten: commit them. " + r, AudioBanksBuilder.GameBankPath);
            else ctx.Pass(r);
        }
    }

    /// <summary>Sound Catalog usage audit: dead library entries and unused clips that still ship.</summary>
    internal sealed class SoundUsageCheck : ReleaseCheck
    {
        public override string Category => "Audio";
        public override string Name => "Sound usage (dead entries, unused clips)";
        public override int Order => 30;
        public override bool Slow => true;
        public override string Description =>
            "Same scan as Sound Catalog > Usage audit. Dead entries = enum values nothing plays (dead weight in the bank); " +
            "unused clips in the build = download for nothing. Clean up in the Sound Catalog window.";

        public override void Run(ReleaseAuditContext ctx)
        {
            var library = SoundLibraryAccess.FindLibrary();
            if (library == null) { ctx.Fail("AudioLibrary not found"); return; }
            var r = SoundUsageAudit.ScanClips(library);
            SoundUsageAudit.ScanDeadEntries(library, r);
            foreach (string n in r.Notes) ctx.Info(n);
            var unusedShipping = r.Unused.Where(u => u.InBuild).ToList();
            ctx.Each(AuditSeverity.Warn, r.Dead, d => $"Dead entry {d.Def.EnumType.Name}.{d.Name} ({d.Bytes / 1024} KB){(d.ClipStillUsed ? ", clip used elsewhere" : "")}", d => d.ClipPath);
            ctx.Each(AuditSeverity.Warn, unusedShipping, u => $"Unused clip ships in the build ({u.Bytes / 1024} KB)", u => u.ClipPath);
            ctx.Pass($"{r.Direct.Count} direct clip refs, {r.Unused.Count} unused clips ({unusedShipping.Count} in build), {r.Dead.Count} dead entries");
        }
    }

    /// <summary>Music streams from Addressables; a direct reference pulls a track back into the .data download.</summary>
    internal sealed class MusicNotInDataCheck : ReleaseCheck
    {
        private const string MusicFolder = "Assets/_AlexAvgurenok/Audio/Music/";
        public override string Category => "Audio";
        public override string Name => "Music not in the player .data";
        public override int Order => 40;
        public override string Description =>
            "Any direct AudioClip reference to a music track (scene, prefab, SO in the build) puts it into .data (~1.5 MB each). " +
            "Tracks must reach the game only through AudioLibrary._musicTracks (Addressables).";

        public override void Run(ReleaseAuditContext ctx)
        {
            var hits = ctx.Session.PlayerDataDependencies
                .Where(p => p.StartsWith(MusicFolder) && AssetDatabase.GetMainAssetTypeAtPath(p) == typeof(UnityEngine.AudioClip))
                .ToList();
            if (hits.Count == 0) { ctx.Pass("No music clip reachable from player data"); return; }
            ctx.Each(AuditSeverity.Fail, hits, p => "Music track pulled into .data: " + Path.GetFileName(p), p => p);
        }
    }
}
