using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;

namespace Avgurenok.Editor.Release
{
    /// <summary>Helpers shared by release checks: git, YAML field reads, files.</summary>
    [NoAutoStaticsCleanup]
    public static class ReleaseAuditUtil
    {
        public const string ScriptsRoot = "Assets/_AlexAvgurenok/Scripts";

        /// <summary>Runs git in the project root; null + error text when git fails.</summary>
        public static string Git(string args, out string error)
        {
            string output = RunProcess("git", args, out int code, out string err);
            error = null;
            if (output == null) { error = err; return null; }
            if (code != 0) { error = $"git {args} exited {code}: {err}"; return null; }
            return output;
        }

        /// <summary>Runs a tool in the project root (60 s cap). Returns stdout, or null when it could not start.</summary>
        public static string RunProcess(string exe, string args, out int exitCode, out string stderr)
        {
            exitCode = -1;
            stderr = null;
            try
            {
                var psi = new ProcessStartInfo(exe, args)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = System.Text.Encoding.UTF8,
                    WorkingDirectory = Directory.GetCurrentDirectory(),
                };
                using var p = Process.Start(psi);
                var errTask = p!.StandardError.ReadToEndAsync();
                string output = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(60000))
                {
                    p.Kill();
                    stderr = $"{exe} {args} timed out";
                    return null;
                }
                stderr = errTask.Result.Trim();
                exitCode = p.ExitCode;
                return output;
            }
            catch (Exception e)
            {
                stderr = $"{exe} {args} failed to start: {e.Message}";
                return null;
            }
        }

        /// <summary>`git status --porcelain` lines for the given pathspecs (quoted paths unquoted, -z not used).</summary>
        public static List<(string code, string path)> GitStatus(string pathspecs, out string error)
        {
            string text = Git("-c core.quotepath=false status --porcelain -- " + pathspecs, out error);
            var list = new List<(string, string)>();
            if (text == null) return list;
            foreach (string line in text.Split('\n'))
            {
                if (line.Length < 4) continue;
                string path = line.Substring(3).Trim().Trim('"');
                int arrow = path.IndexOf(" -> ", StringComparison.Ordinal);
                if (arrow >= 0) path = path.Substring(arrow + 4);
                list.Add((line.Substring(0, 2), path));
            }
            return list;
        }

        /// <summary>Value of the first top-level-ish "key: value" line in a YAML asset (indent-insensitive), or null.</summary>
        public static string YamlValue(string text, string key)
        {
            var m = Regex.Match(text, @"^\s*" + Regex.Escape(key) + @":[ \t]*(.*)$", RegexOptions.Multiline);
            return m.Success ? m.Groups[1].Value.Trim() : null;
        }

        /// <summary>Value for <paramref name="platform"/> inside a per-platform YAML map like "managedStrippingLevel:\n    WebGL: 2".</summary>
        public static string YamlPlatformValue(string text, string map, string platform)
        {
            var m = Regex.Match(text, @"^  " + Regex.Escape(map) + @":[ \t]*\r?\n((?:    .*\r?\n)*)", RegexOptions.Multiline);
            if (!m.Success) return null;
            var v = Regex.Match(m.Groups[1].Value, @"^    " + Regex.Escape(platform) + @":[ \t]*(.*)$", RegexOptions.Multiline);
            return v.Success ? v.Groups[1].Value.Trim() : null;
        }

        /// <summary>GUIDs of a YAML object list like "preloadedAssets:\n  - {fileID: .., guid: X, type: 2}".</summary>
        public static List<string> YamlGuidList(string text, string key)
        {
            var m = Regex.Match(text, @"^  " + Regex.Escape(key) + @":[ \t]*\r?\n((?:  - .*\r?\n)*)", RegexOptions.Multiline);
            var list = new List<string>();
            if (!m.Success) return list;
            foreach (Match g in Regex.Matches(m.Groups[1].Value, @"guid: ([0-9a-f]{32})")) list.Add(g.Groups[1].Value);
            return list;
        }

        /// <summary>Runtime C# files (no Editor folders, no Obsolete_code_not_used).</summary>
        public static IEnumerable<string> RuntimeScripts() =>
            Directory.EnumerateFiles(ScriptsRoot, "*.cs", SearchOption.AllDirectories)
                .Select(p => p.Replace('\\', '/'))
                .Where(p => !p.Contains("/Editor/") && !p.Contains("Obsolete_code_not_used"));

        public static string Mb(long bytes) => $"{bytes / 1048576.0:0.0} MB";
    }
}
