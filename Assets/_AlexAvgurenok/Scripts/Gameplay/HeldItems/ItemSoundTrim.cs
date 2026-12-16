using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Per-prefab loudness trim for the base item sounds: multiplies the AudioTuning value (1 = as tuned).
    /// Use it to compensate one clip that is recorded louder or quieter than the rest; change the shared level
    /// in AudioTuning -> HeldItems instead.
    /// </summary>
    [Serializable]
    public class ItemSoundTrim
    {
        [Min(0f)] public float pickup = 1f;
        [Min(0f)] public float use = 1f;
        [Min(0f)] public float throwItem = 1f;
        [Min(0f)] public float pickupFriction = 1f;
        [Min(0f)] public float refused = 1f;
        [Min(0f)] public float fall = 1f;

        public static SfxTune Scale(in SfxTune tune, float k) =>
            new() { volume = Mathf.Clamp01(tune.volume * k), spatial = tune.spatial };
    }
}
