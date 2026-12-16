using Unity.Scripting.LifecycleManagement;
﻿using UnityEngine;

namespace Avgurenok.API
{
    // Single source of truth for valid window resolutions.
    // Everything from settings goes through Sanitize before Screen.SetResolution.
    public static class DisplayResolutionValidator
    {
        public const int MinWindowWidth = 640;
        public const int MinWindowHeight = 360;
        // Title bar and taskbar eat into the work area and there is no exact API, so keep a margin;
        // a window sized to native loses its title bar.
        private const int WindowedChromeReserve = 80;

#if UNITY_EDITOR
        /// <summary>Editor only: behave like the web player (menus hide window lines, settings never resize). For previews.</summary>
        [NoAutoStaticsCleanup]
        public static bool SimulateBrowserInEditor { get; set; }
#endif

        /// <summary>
        /// The web player: the page sizes the canvas (CSS size × devicePixelRatio, see the IronMaw WebGL template)
        /// and the browser owns fullscreen. Screen.SetResolution there resizes the canvas against the page, and a
        /// fullscreen mode turns the next click into a fullscreen request, so the game never touches the window.
        /// </summary>
        public static bool BrowserOwnsWindow =>
#if UNITY_WEBGL && !UNITY_EDITOR
            true;
#elif UNITY_EDITOR
            SimulateBrowserInEditor;
#else
            false;
#endif

        public static Vector2Int GetNativeResolution()
        {
            Resolution[] available = Screen.resolutions;
            if (available.Length > 0)
            {
                Resolution best = available[0];
                foreach (Resolution resolution in available)
                {
                    if (resolution.width * (long)resolution.height > best.width * (long)best.height)
                        best = resolution;
                }
                if (best.width > 0 && best.height > 0) return new Vector2Int(best.width, best.height);
            }

            Resolution current = Screen.currentResolution;
            if (current.width > 0 && current.height > 0) return new Vector2Int(current.width, current.height);

            return new Vector2Int(Mathf.Max(Screen.width, MinWindowWidth), Mathf.Max(Screen.height, MinWindowHeight));
        }

        public static Vector2Int Sanitize(int width, int height, FullScreenMode mode)
        {
            Vector2Int native = GetNativeResolution();

            if (width <= 0 || height <= 0) return native;

            // Borderless must match the desktop; anything else gets scaled by the compositor (bars or blur).
            if (mode == FullScreenMode.FullScreenWindow || mode == FullScreenMode.MaximizedWindow)
                return native;

            if (mode == FullScreenMode.ExclusiveFullScreen)
                return IsExclusiveModeSupported(width, height) ? new Vector2Int(width, height) : native;

            // Windowed: must fit inside the work area.
            int maxWidth = Mathf.Max(MinWindowWidth, native.x - WindowedChromeReserve / 2);
            int maxHeight = Mathf.Max(MinWindowHeight, native.y - WindowedChromeReserve);

            return new Vector2Int(
                Mathf.Clamp(width, MinWindowWidth, maxWidth),
                Mathf.Clamp(height, MinWindowHeight, maxHeight));
        }

        private static bool IsExclusiveModeSupported(int width, int height)
        {
            Resolution[] available = Screen.resolutions;
            if (available.Length == 0) return false;   // Empty list: nothing to trust.

            foreach (Resolution resolution in available)
            {
                if (resolution.width == width && resolution.height == height) return true;
            }
            return false;
        }
    }
}