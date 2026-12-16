using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

namespace Avgurenok.Editor
{
    /// <summary>
    /// 🧹 Works around a bug in com.unity.netcode 7.0.0's GhostBehaviourSerializedSortOrder build hooks
    /// (the package comes in with NGO 3.0.0). Its OnPostprocessBuild deletes
    /// Assets/netcode-build-assets-temp with FileUtil, straight from disk, so the AssetDatabase
    /// still believes the folder exists. On the next build in the same editor session, IsValidFolder
    /// says yes, CreateFolder is skipped, and CreateAsset fails:
    ///   "Parent directory must exist before creating asset at Assets/netcode-build-assets-temp/script-order.asset"
    /// That gives 2 build errors and a player without the sort order. We run before the package's
    /// hook and put the folder back on disk.
    ///
    /// Known leftover we can't fix from here: the same hooks leave NetcodeConfig + a dangling
    /// script-order reference in the active Build Profile's preloadedAssets on disk (the profile keeps
    /// its own PlayerSettings copy, and the public API doesn't write it back). Harmless noise, so
    /// revert the profile after building and don't commit it.
    /// </summary>
    internal sealed class NetcodeBuildHygiene : IPreprocessBuildWithReport
    {
        private const string TempFolder = "Assets/netcode-build-assets-temp";

        public int callbackOrder => int.MinValue;

        public void OnPreprocessBuild(BuildReport report)
        {
            // Recreate it on disk rather than trying to un-register it: DeleteAsset on a folder that's
            // already gone is a silent no-op and leaves the stale entry in place (verified). With the
            // folder physically back, the package's CreateAsset succeeds and its postprocess removes it.
            if (AssetDatabase.IsValidFolder(TempFolder) && !Directory.Exists(TempFolder))
                Directory.CreateDirectory(TempFolder);
        }
    }
}
