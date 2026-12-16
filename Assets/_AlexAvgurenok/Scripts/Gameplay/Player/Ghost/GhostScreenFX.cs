using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    [Serializable]
    public class GhostScreenStyle
    {
        [Tooltip("ColorAdjustments.saturation delta: -100 = black and white. Every other grading source is silenced for a ghost.")]
        [Range(-100f, 0f)] public float Saturation = -100f;
        [Range(-100f, 100f)] public float Contrast = 12f;
        [Tooltip("White edge vignette, Vignette.intensity units (drawn at 270p by the dither pass). Must beat the " +
                 "gameplay profile's own 0.25 dark vignette.")]
        [Range(0f, 1f)] public float VignetteIntensity = 0.3f;
        public Color VignetteColor = Color.white;
    }

    /// <summary>
    /// The ghost's perception: a black-and-white world through GlobalVolumeCompositor (the only grading source left
    /// for a ghost, see IGhostVolumeEffectSource) and a white pixel vignette (PixelVignette). Local owner only, created
    /// by PlayerGhost on becoming a ghost and destroyed on revival.
    /// </summary>
    public class GhostScreenFX : MonoBehaviour, IGhostVolumeEffectSource
    {
        private GlobalVolumeCompositor _compositor;
        private GhostScreenStyle _style;

        public float ExposureEvDelta => 0f;
        public float LensDistortionDelta => 0f;
        public float TemperatureDelta => 0f;
        public float TintDelta => 0f;
        public float SaturationDelta => _spectating ? 0f : _style.Saturation;
        public float ContrastDelta => _spectating ? 0f : _style.Contrast;
        public float FogAttenuationMultiplier => 1f;
        public float VignetteIntensity => _spectating ? 0f : _style.VignetteIntensity;
        public Color VignetteColor => _style.VignetteColor;

        private bool _spectating;

        /// <summary>Watching through living eyes (GhostSpectator): no black and white, no white edge.</summary>
        public void SetSpectating(bool spectating)
        {
            _spectating = spectating;
        }

        public static GhostScreenFX Create(PlayerComponentsContainer player, GhostScreenStyle style)
        {
            var root = new GameObject("[GhostScreen]");
            var fx = root.AddComponent<GhostScreenFX>();
            fx._style = style;

            fx._compositor = player.GetComponentInChildren<GlobalVolumeCompositor>(true);
            if (fx._compositor != null) fx._compositor.Register(fx);
            else Debug.LogError($"[{nameof(GhostScreenFX)}] No GlobalVolumeCompositor on the player: the ghost world stays in color.", player);
            return fx;
        }

        private void OnDestroy()
        {
            if (_compositor != null) _compositor.Unregister(this);
        }
    }
}
