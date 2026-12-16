using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// World-sound weather (leg conditions: a whiteout muffles and shortens sounds). The low-pass caps the world bus
    /// (SFX + TrainAmbient, so the train's own engine too) while the local player is off the train (TrainWarmthAudio;
    /// Web mirrors the bus). The reach cut is read by the SFX pool for every 3D one-shot and loop it starts.
    /// Zero = no effect.
    /// </summary>
    public static partial class AcousticWeather
    {
        /// <summary>World bus low-pass cutoff outside the train, Hz; 0 = none.</summary>
        [AutoStaticsCleanup] public static float LowPassHz { get; set; }

        /// <summary>Share of the max distance taken off 3D world sounds, 0..0.8.</summary>
        [AutoStaticsCleanup] public static float RangeCut { get; set; }

        /// <summary>The pool's max distance after the cut.</summary>
        public static float Reach(float maxDistance) => maxDistance * (1f - Mathf.Clamp(RangeCut, 0f, 0.8f));
    }
}
