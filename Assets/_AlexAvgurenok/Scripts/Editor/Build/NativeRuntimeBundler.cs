using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Copies the Visual C++ Runtime next to the built game (app-local deployment).
    ///
    /// Without it, on a clean machine with no VC++ Redistributable, voice chat fails:
    ///   [Dissonance:Core] Dependency Error: Unable to load DLL 'opus' ... (WinError:0000007e)
    /// along with AppUINativePlugin.dll and WinPixEventRuntime.dll.
    ///
    /// Diagnostic trap: WinError 126 (ERROR_MOD_NOT_FOUND) means both "DLL missing" and "a dependency
    /// is missing". Here opus.dll was present but VCRUNTIME140.dll, which is not part of Windows, was not.
    /// UnityPlayer.dll links the CRT statically, so the game starts fine and only third-party /MD plugins
    /// fail. macOS is unaffected (opus.bundle).
    ///
    /// We copy to TWO places on purpose: LoadLibrary's dependency search order depends on the flags Unity
    /// used. The normal search covers the EXE folder; LOAD_WITH_ALTERED_SEARCH_PATH covers the DLL's own
    /// folder. One location is not guaranteed across Windows/Unity versions; two cost ~4 MB.
    /// </summary>
    public sealed class NativeRuntimeBundler : IPostprocessBuildWithReport
    {
        private const string SourceRelativeToProject = "BuildResources/VCRuntime/x64";

        // Where Unity puts native plugins inside Data; the second search location.
        private const string PluginsSubPath = "Plugins/x86_64";

        public int callbackOrder => 0;

        public void OnPostprocessBuild(BuildReport report)
        {
            if (report == null) return;

            BuildSummary summary = report.summary;

            if (summary.platform != BuildTarget.StandaloneWindows64)
            {
                // Only x64 is shipped in BuildResources; stay silent on other targets.
                return;
            }

            if (summary.result == BuildResult.Failed || summary.result == BuildResult.Cancelled)
                return;

            string outputPath = summary.outputPath;
            if (string.IsNullOrEmpty(outputPath))
            {
                Debug.LogError("[NativeRuntimeBundler] BuildReport has no outputPath. " +
                               "Visual C++ Runtime was NOT bundled. Voice chat will not work " +
                               "on machines without the VC++ Redistributable.");
                return;
            }

            string sourceDirectory = Path.Combine(GetProjectRoot(), SourceRelativeToProject);
            if (!Directory.Exists(sourceDirectory))
            {
                // LogError, not a silent skip: a missing folder reproduces the exact bug this guards
                // against, and otherwise it would only surface on someone else's machine.
                Debug.LogError($"[NativeRuntimeBundler] Folder '{sourceDirectory}' not found. " +
                               "Visual C++ Runtime was not bundled; voice chat (opus.dll) will fail " +
                               "on machines without the VC++ Redistributable. See BuildResources/VCRuntime/README.md.");
                return;
            }

            string[] runtimeFiles = Directory.GetFiles(sourceDirectory, "*.dll");
            if (runtimeFiles.Length == 0)
            {
                Debug.LogError($"[NativeRuntimeBundler] No .dll files in '{sourceDirectory}'. " +
                               "Visual C++ Runtime was not bundled; see BuildResources/VCRuntime/README.md.");
                return;
            }

            string executableDirectory = Path.GetDirectoryName(outputPath);
            if (string.IsNullOrEmpty(executableDirectory))
            {
                Debug.LogError($"[NativeRuntimeBundler] Could not resolve the EXE folder from '{outputPath}'.");
                return;
            }

            string dataDirectory = Path.Combine(
                executableDirectory,
                Path.GetFileNameWithoutExtension(outputPath) + "_Data");

            int copied = CopyInto(runtimeFiles, executableDirectory, out string firstError);

            // Second target only if Data exists; nonstandard build layouts may lack it, which is not fatal.
            string pluginsDirectory = Path.Combine(dataDirectory, PluginsSubPath);
            if (Directory.Exists(dataDirectory))
                CopyInto(runtimeFiles, pluginsDirectory, out _);

            if (firstError != null)
            {
                Debug.LogError($"[NativeRuntimeBundler] Copying the Visual C++ Runtime failed: {firstError}. " +
                               "Voice chat may not work on machines without the VC++ Redistributable.");
                return;
            }

            Debug.Log($"[NativeRuntimeBundler] Visual C++ Runtime bundled: {copied} file(s) → " +
                      $"'{executableDirectory}' and '{pluginsDirectory}'. " +
                      "Voice chat no longer depends on the player having the VC++ Redistributable.");
        }

        private static int CopyInto(string[] files, string targetDirectory, out string firstError)
        {
            firstError = null;
            int copied = 0;

            try
            {
                Directory.CreateDirectory(targetDirectory);
            }
            catch (Exception e)
            {
                firstError = $"could not create '{targetDirectory}': {e.Message}";
                return 0;
            }

            foreach (string file in files)
            {
                string destination = Path.Combine(targetDirectory, Path.GetFileName(file));
                try
                {
                    File.Copy(file, destination, overwrite: true);
                    copied++;
                }
                catch (Exception e)
                {
                    firstError ??= $"'{Path.GetFileName(file)}' → '{targetDirectory}': {e.Message}";
                }
            }

            return copied;
        }

        // BuildResources sits next to Assets, not inside it, so Unity never imports the runtime
        // DLLs as assets or ships them as plugins.
        private static string GetProjectRoot()
        {
            DirectoryInfo assets = new(Application.dataPath);
            return assets.Parent?.FullName ?? Application.dataPath;
        }
    }
}
