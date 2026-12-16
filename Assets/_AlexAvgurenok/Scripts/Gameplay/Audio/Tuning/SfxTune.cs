using System;
using Avgurenok.API;
using Sirenix.OdinInspector;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Where a sound carries: a named <see cref="SpatialPreset"/>, or (when <c>custom</c> is ticked) explicit
    /// min/max distances for this one sound.
    /// </summary>
    [Serializable]
    public struct SpatialRef
    {
        public SpatialPreset preset;
        [Tooltip("Ignore the preset and use the distances below.")]
        public bool custom;
        [ShowIf(nameof(custom)), Min(0.1f)] public float minDistance;
        [ShowIf(nameof(custom)), Min(1f)] public float maxDistance;

        public SpatialRef(SpatialPreset preset)
        {
            this.preset = preset;
            custom = false;
            minDistance = 1f;
            maxDistance = 25f;
        }

        /// <summary>A one-off reach for one sound that no shared preset fits.</summary>
        public SpatialRef(float minDistance, float maxDistance)
        {
            preset = SpatialPreset.World;
            custom = true;
            this.minDistance = minDistance;
            this.maxDistance = maxDistance;
        }

        public SFXRolloff Resolve(float? lowPassCutoffHz = null) => custom
            ? new SFXRolloff(minDistance, maxDistance, AudioRolloffMode.Linear, lowPassCutoffHz)
            : SpatialPresetsSO.Instance.Get(preset, lowPassCutoffHz);
    }

    /// <summary>One tunable sound: base volume plus where it carries. Lives in AudioTuning.</summary>
    [Serializable]
    public struct SfxTune
    {
        [Range(0f, 1f)] public float volume;
        public SpatialRef spatial;

        public SfxTune(float volume, SpatialPreset preset)
        {
            this.volume = volume;
            spatial = new SpatialRef(preset);
        }

        public SfxTune(float volume, float minDistance, float maxDistance)
        {
            this.volume = volume;
            spatial = new SpatialRef(minDistance, maxDistance);
        }

        public SFXRolloff Rolloff(float? lowPassCutoffHz = null) => spatial.Resolve(lowPassCutoffHz);
    }

    /// <summary>
    /// A sound choice plus its level and reach, all in AudioTuning: the component only asks "play the altar-accept cue".
    /// <c>sfx = None</c> means silent.
    /// </summary>
    [Serializable]
    public struct SfxCue
    {
        public SFXType sfx;
        public SfxTune tune;

        public SfxCue(SFXType sfx, float volume, SpatialPreset preset)
        {
            this.sfx = sfx;
            tune = new SfxTune(volume, preset);
        }

        public SfxCue(SFXType sfx, float volume, float minDistance, float maxDistance)
        {
            this.sfx = sfx;
            tune = new SfxTune(volume, minDistance, maxDistance);
        }

        public bool IsSet => sfx != SFXType.None;
    }

    /// <summary>
    /// A 2D UI sound plus its level, for cues that play in the main menu (wardrobe): menu code never plays an SFXType,
    /// whose clip may still be downloading (game SFX bank, GameSfxGate). <c>ui = None</c> means silent.
    /// </summary>
    [Serializable]
    public struct UiCue
    {
        public UISoundType ui;
        [Range(0f, 1f)] public float volume;

        public UiCue(UISoundType ui, float volume)
        {
            this.ui = ui;
            this.volume = volume;
        }

        public bool IsSet => ui != UISoundType.None;
    }

    /// <summary>
    /// Per-prefab exception to the AudioTuning defaults (the harpoon shot must carry 200 m, a pistol-like item
    /// must be loud). Off by default = the tuning value wins. Components add ONE field of this type and call
    /// <see cref="Apply"/>; no per-site conditions.
    /// </summary>
    [Serializable]
    public class SfxOverride
    {
        [Tooltip("Off = the AudioTuning value is used unchanged.")]
        public bool enabled;
        [ShowIf(nameof(enabled))] public SpatialRef spatial = new(SpatialPreset.Gunshot);
        [ShowIf(nameof(enabled)), Range(0f, 2f), Tooltip("Multiplies the tuned volume.")]
        public float volumeScale = 1f;

        public SfxTune Apply(in SfxTune baseline) =>
            !enabled ? baseline : new SfxTune { volume = Mathf.Clamp01(baseline.volume * volumeScale), spatial = spatial };
    }
}
