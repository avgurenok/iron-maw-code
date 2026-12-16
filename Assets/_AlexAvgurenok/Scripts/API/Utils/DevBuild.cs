using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// Runtime gate for dev-only code. Replaces the deprecated DEVELOPMENT_BUILD directive
    /// (Unity 6000.7 UAC0009): true in the Editor and in Development Builds, false in release.
    /// </summary>
    public static class DevBuild
    {
        // Debug.isDebugBuild is always true in the Editor.
        public static bool IsEnabled => Debug.isDebugBuild;
    }
}
