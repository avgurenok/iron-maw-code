using Unity.Scripting.LifecycleManagement;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace Avgurenok.API
{
    /// <summary>
    /// Gate that render passes query before drawing.
    /// Static on purpose rather than a ServiceLocator service: passes are created by pipeline deserialization
    /// (no DI reaches them) and Execute() runs every frame, so a per-frame lookup for a session-constant value is waste.
    /// GraphicsCapabilityService writes; passes read. Main thread only (Shader.isSupported is an engine call).
    /// </summary>
    public static partial class GraphicsFallback
    {
        /// <summary>
        /// Set by GraphicsCapabilityService on startup. Defaults to true so nothing disappears
        /// before the service initializes (or when it is absent from the scene).
        /// </summary>
        [AutoStaticsCleanup]
        public static bool DecorativePassesAllowed { get; set; } = true;

        [AutoStaticsCleanup]
        private static readonly Dictionary<EntityId, bool> ShaderSupportCache = new();

        /// <summary>
        /// Without this, the engine logs "ShaderProgram is unsupported..." every frame without naming the shader.
        /// Here the shader is named exactly once and then never drawn.
        /// </summary>
        public static bool IsShaderUsable(Shader shader)
        {
            if (shader == null) return false;

            EntityId key = shader.GetEntityId();
            if (ShaderSupportCache.TryGetValue(key, out bool cached)) return cached;

            bool usable = shader.isSupported;
            ShaderSupportCache[key] = usable;

            if (!usable)
            {
                Debug.LogWarning($"[GraphicsFallback] Shader '{shader.name}' is not supported by this GPU " +
                                 $"({SystemInfo.graphicsDeviceName}, {SystemInfo.graphicsDeviceType}, " +
                                 $"shader level {SystemInfo.graphicsShaderLevel}). Pass disabled for this session.");
            }

            return usable;
        }

        public static bool IsMaterialUsable(Material material)
            => material != null && IsShaderUsable(material.shader);

        /// <summary>For decorative passes (dither/scanlines/glitch): the material must be usable and the tier must allow decorations.</summary>
        public static bool CanDrawDecorative(Material material)
            => DecorativePassesAllowed && IsMaterialUsable(material);

        /// <summary>Clears the cache, e.g. after a graphics API/device change in the editor.</summary>
        public static void ResetCache() => ShaderSupportCache.Clear();

        /// <summary>
        /// Returns the first of <paramref name="preferences"/> this GPU can actually render to, or GraphicsFormat.None,
        /// in which case the caller must skip the effect. An unsupported render target format does not throw:
        /// blits silently write nothing and the effect turns black with no error in the log.
        /// Not cached on purpose: called once per buffer lifetime from Ensure*Buffer(), not per frame.
        /// </summary>
        public static GraphicsFormat ResolveRenderFormat(string owner, params GraphicsFormat[] preferences)
        {
            if (preferences == null || preferences.Length == 0) return GraphicsFormat.None;

            for (int i = 0; i < preferences.Length; i++)
            {
                GraphicsFormat format = preferences[i];
                if (format == GraphicsFormat.None) continue;
                if (!SystemInfo.IsFormatSupported(format, GraphicsFormatUsage.Render)) continue;

                if (i > 0)
                {
                    Debug.LogWarning($"[GraphicsFallback] {owner}: format {preferences[0]} is not supported " +
                                     $"as a render target on {SystemInfo.graphicsDeviceType} " +
                                     $"({SystemInfo.graphicsDeviceName}); using {format}.");
                }

                return format;
            }

            Debug.LogWarning($"[GraphicsFallback] {owner}: none of the {preferences.Length} formats is " +
                             $"supported as a render target on {SystemInfo.graphicsDeviceType}. Effect disabled.");

            return GraphicsFormat.None;
        }
    }
}
