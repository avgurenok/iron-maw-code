using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Local weather on top of the monster-driven storm (leg conditions: hard frost snows heavily). Zero = no effect.
    /// Written by LegConditionEnvironment and StationSunGate, read by VoidWeatherDirector (storm floor), PSXSnowfall
    /// (density) and VoidDirectionalLightCorruption (sun tint).
    /// </summary>
    public static partial class WeatherOverrides
    {
        /// <summary>The storm never drops below this, 0..1.</summary>
        [AutoStaticsCleanup] public static float StormFloor { get; set; }

        /// <summary>Storm x (1 - this), applied after the floor, 0..1 (whiteout: no wind at all).</summary>
        [AutoStaticsCleanup] public static float StormCut { get; set; }

        /// <summary>Snowfall density x (1 + this).</summary>
        [AutoStaticsCleanup] public static float SnowDensityBoost { get; set; }

        /// <summary>Sun color x this while <see cref="HasSunTint"/> (VoidDirectionalLightCorruption applies it).</summary>
        [AutoStaticsCleanup] public static Color SunTint { get; set; }
        [AutoStaticsCleanup] public static bool HasSunTint { get; set; }

        public static Color SunTintOrWhite => HasSunTint ? SunTint : Color.white;
    }
}
