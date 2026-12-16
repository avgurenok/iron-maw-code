using System;
using System.IO;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// GameAnalytics SDK 8.4.0 ships CONTRIBUTING.md without a .meta, so every Editor start logs
    /// "has no meta file, but it's in an immutable folder". Writes the missing .meta into the
    /// package cache once; the warning stops from the next start. Self-heals after a Library wipe
    /// or a package update (the new cache folder gets patched on the first load).
    /// </summary>
    [InitializeOnLoad, NoAutoStaticsCleanup]
    static class PackageCacheMetaFixer
    {
        const string PackagePrefix = "com.gameanalytics.sdk@";
        static readonly string[] MissingMetaFiles = { "CONTRIBUTING.md" };

        static PackageCacheMetaFixer()
        {
            try
            {
                string cache = Path.Combine(Directory.GetCurrentDirectory(), "Library", "PackageCache");
                if (!Directory.Exists(cache)) return;
                foreach (string pkg in Directory.GetDirectories(cache, PackagePrefix + "*"))
                foreach (string file in MissingMetaFiles)
                {
                    string asset = Path.Combine(pkg, file);
                    string meta = asset + ".meta";
                    if (!File.Exists(asset) || File.Exists(meta)) continue;
                    File.WriteAllText(meta,
                        "fileFormatVersion: 2\nguid: " + GUID.Generate() + "\nTextScriptImporter:\n  externalObjects: {}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n");
                    Debug.Log($"[PackageCacheMetaFixer] Wrote missing meta: {meta}");
                }
            }
            catch (Exception e)
            {
                Debug.LogError("[PackageCacheMetaFixer] Failed to patch package cache metas.");
                Debug.LogException(e);
            }
        }
    }
}
