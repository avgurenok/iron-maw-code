using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The ONLY thing in the project allowed to write GlobalGameRenderingVolume parameters.
    /// Mirrors CameraEffectsCompositor one level up: independent IGlobalVolumeEffectSource
    /// components report deltas, this sums them and applies once per frame in LateUpdate.
    ///
    /// Exists because Exposure now has two claimants (AdrenalinCameraFX pushes it up while
    /// boosted, TrainWarmthPostFX pulls it down with distance from the train) and a raw
    /// last-writer-wins race between them would make adrenalin flicker exactly where it
    /// matters most — far from the train, in the dark.
    ///
    /// Base values are captured from the runtime-cloned profile the first time the volume
    /// resolves, so every delta is relative to whatever the artist set in the asset. Restores
    /// them on disable — Volume profiles are scene-lifetime state and do NOT self-revert. 🎛️
    /// </summary>
    [DefaultExecutionOrder(200)] // after every source's Update (AdrenalinCameraFX is 100)
    public class GlobalVolumeCompositor : MonoBehaviour
    {
        private static readonly int FogDensityBoostId = Shader.PropertyToID("_IM_FogDensityBoost");

        private readonly List<IGlobalVolumeEffectSource> _sources = new();

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private GlobalGameRenderingVolume _globalVolume;
        private IDisposable _volumeSubscription;

        // URP: no separate Exposure component, it is folded into ColorAdjustments.postExposure.
        private LensDistortion _lensDistortion;
        private WhiteBalance _whiteBalance;
        private ColorAdjustments _colorAdjustments;
        private Vignette _vignette;
        private ShadowsMidtonesHighlights _shadowsMidtones; // only BrightPicture writes it
        private Vector4 _baseShadows;
        private bool _baseShadowsOverride;

        private float _baseVignetteIntensity;
        private Color _baseVignetteColor;
        private float _basePostExposure;
        private float _baseLensDistortionIntensity;
        private float _baseTemperature;
        private float _baseTint;
        private float _baseSaturation;
        private float _baseContrast;

        private bool _basesCaptured;
        private bool _hasWritten;

        /// <summary>
        /// The deltas this compositor applied last frame (neutral when silent). A living owner broadcasts them so a ghost
        /// watching through its eyes sees the same grade (PlayerSpectateView).
        /// </summary>
        public VolumeGrading LastGrading { get; private set; } = VolumeGrading.Neutral;

        // ─── Registration ─────────────────────────────────────────────────────────

        public void Register(IGlobalVolumeEffectSource source)
        {
            if (!_sources.Contains(source)) _sources.Add(source);
        }

        public void Unregister(IGlobalVolumeEffectSource source) => _sources.Remove(source);

        // ─── Lifecycle ────────────────────────────────────────────────────────────

        private void OnEnable()
        {
            _volumeSubscription = _registry.Value.Subscribe<GlobalGameRenderingVolume>(
                onAdd: volume => { _globalVolume = volume; CacheOverrides(); },
                onRemove: volume =>
                {
                    if (_globalVolume != volume) return;
                    RestoreBaseValues();
                    _globalVolume = null;
                });
        }

        private void OnDisable()
        {
            _volumeSubscription?.Dispose();
            _volumeSubscription = null;
            RestoreBaseValues();
        }

        // ─── Apply ────────────────────────────────────────────────────────────────

        private void LateUpdate()
        {
            if (!_basesCaptured) return;

            // Lives on EVERY player prefab, but sources register only on the local (owner) one, so an
            // empty list means "remote copy, stay silent"; otherwise all compositors would fight over one Volume.
            // The death view shows the world without gameplay grading (warmth, frost, adrenalin).
            if (_sources.Count == 0 || PlayerDeathCamera.IsActive)
            {
                LastGrading = VolumeGrading.Neutral;
                RestoreBaseValues();
                return;
            }

            _hasWritten = true;

            float exposureSum = 0f;
            float lensDistortionSum = 0f;
            float temperatureSum = 0f;
            float tintSum = 0f;
            float saturationSum = 0f;
            float contrastSum = 0f;
            float fogProduct = 1f;
            // A ghost sees none of the living's grading (warmth, frost, adrenalin): only its own black and white.
            // Its own vignette must not compete with the profile's dark base either (MAX would hide a weak white edge).
            bool ghost = PlayerGhost.LocalIsGhost;
            float vignetteIntensity = ghost ? 0f : _baseVignetteIntensity;
            float floor = vignetteIntensity;
            Color vignetteColor = _baseVignetteColor;
            // Threat colors blend by squared excess over the base instead of a hard winner-takes-all, so two claimants
            // trading the lead (owl dread red vs heat-loss black) never snap the color on the crossover frame.
            Color colorSum = Color.clear;
            float colorWeight = 0f;
            float ambientIntensity = 0f;
            float ambientBlend = 0f;
            Color ambientColor = _baseVignetteColor;
            foreach (var source in _sources)
            {
                if (ghost && source is not IGhostVolumeEffectSource) continue;
                exposureSum += source.ExposureEvDelta;
                lensDistortionSum += source.LensDistortionDelta;
                temperatureSum += source.TemperatureDelta;
                tintSum += source.TintDelta;
                saturationSum += source.SaturationDelta;
                contrastSum += source.ContrastDelta;
                fogProduct *= source.FogAttenuationMultiplier;

                float requested = source.VignetteIntensity;
                if (source.VignetteIsAmbient)
                {
                    float blend = Mathf.Clamp01(source.VignetteAmbientBlend);
                    if (requested > _baseVignetteIntensity && blend > ambientBlend)
                    {
                        ambientBlend = blend;
                        ambientIntensity = Mathf.Lerp(_baseVignetteIntensity, requested, blend);
                        ambientColor = Color.Lerp(_baseVignetteColor, source.VignetteColor, blend);
                    }
                    continue;
                }
                if (requested > floor)
                {
                    float excess = requested - floor;
                    colorSum += source.VignetteColor * (excess * excess);
                    colorWeight += excess * excess;
                }
                if (requested > vignetteIntensity) vignetteIntensity = requested;
            }

            if (colorWeight > 0f) vignetteColor = colorSum / colorWeight;

            if (ambientBlend > 0f)
            {
                // A threat (owl heartbeat, heat loss) is layered over the ambient tint: its own color takes over as its
                // intensity reaches the ambient level, so a beat never shows up in the cold blue.
                float threat = Mathf.Clamp01((vignetteIntensity - _baseVignetteIntensity)
                                             / Mathf.Max(ambientIntensity - _baseVignetteIntensity, 0.001f));
                vignetteColor = vignetteIntensity > _baseVignetteIntensity ? Color.Lerp(ambientColor, vignetteColor, threat) : ambientColor;
                vignetteIntensity = Mathf.Max(vignetteIntensity, ambientIntensity);
            }

            ApplyChannels(exposureSum, lensDistortionSum, temperatureSum, tintSum, saturationSum, contrastSum, fogProduct,
                vignetteIntensity, vignetteColor);
            LastGrading = new VolumeGrading
            {
                Exposure = exposureSum, LensDistortion = lensDistortionSum, Temperature = temperatureSum, Tint = tintSum,
                Saturation = saturationSum, Contrast = contrastSum, FogAttenuation = fogProduct,
                // Only a source's request above the base counts: the base itself is every machine's own.
                VignetteIntensity = vignetteIntensity > _baseVignetteIntensity ? vignetteIntensity : 0f,
                VignetteColor = vignetteColor,
            };
        }

        private void ApplyChannels(float exposureSum, float lensDistortionSum, float temperatureSum,
                                   float tintSum, float saturationSum, float contrastSum, float fogProduct,
                                   float vignetteIntensity, Color vignetteColor)
        {
            if (_vignette != null)
            {
                _vignette.intensity.value = Mathf.Clamp01(vignetteIntensity);
                _vignette.color.value = vignetteColor;
                // The component is inactive in the profile; the dither pass draws it at 270p.
                PixelVignette.Set(Mathf.Clamp01(vignetteIntensity), vignetteColor, _vignette.smoothness.value,
                    _vignette.center.value, _vignette.rounded.value);
            }

            // URP folds exposure into ColorAdjustments.postExposure (EV units, same as HDRP's
            // Exposure.compensation) — no separate component to write.
            if (_colorAdjustments != null)
                _colorAdjustments.postExposure.value = BrightPicture.Enabled
                    ? BrightPicture.PostExposure
                    : _basePostExposure + exposureSum;

            // Range -1..1: negative bulges (barrel), positive pinches; keep the sign, hence Clamp not Clamp01.
            if (_lensDistortion != null)
                _lensDistortion.intensity.value = Mathf.Clamp(_baseLensDistortionIntensity + lensDistortionSum, -1f, 1f);

            if (_whiteBalance != null)
            {
                _whiteBalance.temperature.value = Mathf.Clamp(_baseTemperature + temperatureSum, -100f, 100f);
                _whiteBalance.tint.value = Mathf.Clamp(_baseTint + tintSum, -100f, 100f);
            }

            if (_colorAdjustments != null)
            {
                _colorAdjustments.saturation.value = Mathf.Clamp(_baseSaturation + saturationSum, -100f, 100f);
                _colorAdjustments.contrast.value = Mathf.Clamp(_baseContrast + contrastSum, -100f, 100f);
            }

            // Sources report a visibility multiplier (< 1 = fog closes in); the VF2 shader patch multiplies density by its inverse.
            float fogBoost = BrightPicture.Enabled ? 0f : 1f / Mathf.Max(fogProduct, 0.05f) - 1f;
            Shader.SetGlobalFloat(FogDensityBoostId, fogBoost);

            if (_shadowsMidtones != null)
            {
                bool bright = BrightPicture.Enabled;
                _shadowsMidtones.active |= bright;
                _shadowsMidtones.shadows.overrideState = bright || _baseShadowsOverride;
                _shadowsMidtones.shadows.value = bright ? new Vector4(1f, 1f, 1f, BrightPicture.ShadowsLift) : _baseShadows;
            }
        }

        // ─── Volume Setup ─────────────────────────────────────────────────────────

        private void CacheOverrides()
        {
            VolumeProfile profile = _globalVolume.Volume.profile; // 🔒 auto-clones a runtime instance
            if (profile == null)
            {
                Debug.LogError($"[{nameof(GlobalVolumeCompositor)}] GlobalGameRenderingVolume has no profile — every global channel stays silent.", this);
                return;
            }

            profile.TryGet(out _lensDistortion);
            profile.TryGet(out _whiteBalance);
            profile.TryGet(out _colorAdjustments);
            profile.TryGet(out _vignette);
            profile.TryGet(out _shadowsMidtones);

            WarnIfMissing(_vignette, nameof(Vignette));
            WarnIfMissing(_lensDistortion, nameof(LensDistortion));
            WarnIfMissing(_whiteBalance, nameof(WhiteBalance));
            WarnIfMissing(_colorAdjustments, nameof(ColorAdjustments));

            CaptureBaseValues();
            ForceOverrideStates();
            _basesCaptured = true;
        }

        private void CaptureBaseValues()
        {
            _baseVignetteIntensity = _vignette != null ? _vignette.intensity.value : 0f;
            _baseVignetteColor = _vignette != null ? _vignette.color.value : Color.black;
            _basePostExposure =_colorAdjustments != null ? _colorAdjustments.postExposure.value : 0f;
            _baseLensDistortionIntensity = _lensDistortion != null ? _lensDistortion.intensity.value : 0f;
            _baseTemperature = _whiteBalance != null ? _whiteBalance.temperature.value : 0f;
            _baseTint = _whiteBalance != null ? _whiteBalance.tint.value : 0f;
            _baseSaturation = _colorAdjustments != null ? _colorAdjustments.saturation.value : 0f;
            _baseContrast = _colorAdjustments != null ? _colorAdjustments.contrast.value : 0f;
            if (_shadowsMidtones != null)
            {
                _baseShadows = _shadowsMidtones.shadows.value;
                _baseShadowsOverride = _shadowsMidtones.shadows.overrideState;
            }
        }

        // 🔒 URP (like HDRP) ignores writes to a parameter whose overrideState is false — same trap VoidDreadCameraFX guards.
        private void ForceOverrideStates()
        {
            if (_lensDistortion != null) _lensDistortion.intensity.overrideState = true;
            if (_vignette != null)
            {
                _vignette.intensity.overrideState = true;
                _vignette.color.overrideState = true;
            }
            if (_whiteBalance != null)
            {
                _whiteBalance.temperature.overrideState = true;
                _whiteBalance.tint.overrideState = true;
            }
            if (_colorAdjustments != null)
            {
                _colorAdjustments.postExposure.overrideState = true;
                _colorAdjustments.saturation.overrideState = true;
                _colorAdjustments.contrast.overrideState = true;
            }
        }

        /// <summary>
        /// Idempotent choke point back to the artist-authored state. No-op unless this instance
        /// actually wrote something — a never-active remote copy must never "restore" values that
        /// the local copy is legitimately holding.
        /// </summary>
        private void RestoreBaseValues()
        {
            if (!_basesCaptured || !_hasWritten) return;
            _hasWritten = false;
            ApplyChannels(0f, 0f, 0f, 0f, 0f, 0f, 1f, _baseVignetteIntensity, _baseVignetteColor);
        }

        private void WarnIfMissing(VolumeComponent component, string channelName)
        {
            if (component == null)
                Debug.LogWarning($"[{nameof(GlobalVolumeCompositor)}] Profile has no {channelName} override — that channel will not show.", this);
        }
    }
}