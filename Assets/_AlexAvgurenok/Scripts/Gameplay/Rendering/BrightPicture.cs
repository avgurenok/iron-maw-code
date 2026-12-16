using Unity.Scripting.LifecycleManagement;
using System;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Debug "bright picture": pins post-exposure to a small positive value and hides the
    /// Volumetric Fog 2 volume (volumetric + distant fog). Driven by RenderCheats; static so it
    /// survives in-place restarts. Read by GlobalVolumeCompositor and FogPlayerAnchor.
    /// </summary>
    public static partial class BrightPicture
    {
        /// <summary>Fixed post-exposure (EV) while enabled; all gameplay exposure deltas are ignored.</summary>
        public const float PostExposure = 0.25f;

        /// <summary>ShadowsMidtonesHighlights shadows offset (w; 0 = neutral) while enabled: blacks turn dark gray.</summary>
        public const float ShadowsLift = 0.5f;

        [AutoStaticsCleanup]
        private static bool _enabled;

        [AutoStaticsCleanup]
        public static event Action<bool> Changed;

        public static bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                Changed?.Invoke(value);
            }
        }
    }
}
