using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Mirrors a Light's color and brightness onto glow-mesh renderers via a MaterialPropertyBlock
    /// (never sharedMaterial, which would recolor every user of the asset). At zero brightness the
    /// renderers are disabled outright, since zero emission still leaves ambient/specular response.
    ///
    /// Brightness comes from an optional IEmissiveLightSource rather than comparing Light.intensity
    /// to a value cached in Awake: Awake order is not guaranteed, so a cached baseline can lock in
    /// wrong forever. Unassigned means a plain color mirror at full brightness.
    ///
    /// Runs in LateUpdate at order 100 so it reads after HeldItemClipDetector switches layers and
    /// after brightness sources (GasLamp jitter, TrainHeadlightPressureFlicker) write in Update.
    /// </summary>
    [DefaultExecutionOrder(100)]
    public class VoidLightMaterialSync : MonoBehaviour
    {
        [Header("Source")]
        [Tooltip("The Light whose color and intensity these materials should mirror. Not required to be on this same GameObject.")]
        [SerializeField, RequiredValue] private Light _light;

        [Tooltip("The glow mesh renderer(s) to write — usually 1, but some prefabs duplicate the " +
                 "glass into two overlapping transparent shells and both need the same state.")]
        [SerializeField, RequiredValue] private Renderer[] _renderers;

        [Tooltip("Optional: whatever component is driving this Light's intensity (GasLamp, " +
                 "Flashlight, TrainHeadlightPressureFlicker, ...). When assigned, emission " +
                 "brightness follows its CurrentBrightnessFactor directly and the renderer(s) " +
                 "are disabled outright at factor 0. Leave unassigned for a plain color mirror " +
                 "that's always visible at full brightness.")]
        [SerializeField] private InterfaceReference<IEmissiveLightSource, MonoBehaviour> _brightnessSource;

        [Header("Emission")]
        [Tooltip("Multiplies Light.color into HDR range for _EmissiveColor at full brightness " +
                 "(_brightnessSource factor = 1). Tune against the material's own Emissive " +
                 "Intensity setting in the inspector — this REPLACES that value at runtime, " +
                 "it doesn't add to it.")]
        [SerializeField] private float _emissiveIntensity = 3f;

        [Tooltip("If true, base color also follows Light.color. If false, base color is left " +
                 "untouched and only emission reacts — useful if the bulb's own albedo shouldn't " +
                 "shift, only its glow.")]
        [SerializeField] private bool _syncBaseColor = true;

        private MaterialPropertyBlock _propertyBlock;
        private HeldItemBase _ownerItem;

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int EmissiveColorId = Shader.PropertyToID("_EmissionColor");

        private void Awake()
        {
            _propertyBlock = new MaterialPropertyBlock();
            _ownerItem = GetComponentInParent<HeldItemBase>();
            WarnAboutForeignBrightnessSource();
        }

        /// <summary>
        /// Catches a brightness source that belongs to a different lamp. Duplicated prefab instances
        /// carry overrides along, so one lamp can silently read a neighbor's brightness and end up
        /// with a lit light but black glass. The source must be on this object, its parent/child
        /// branch, or the mirrored Light's own object.
        /// </summary>
        private void WarnAboutForeignBrightnessSource()
        {
            if (!DevBuild.IsEnabled) return;
            MonoBehaviour source = _brightnessSource?.UnderlyingValue;
            if (source == null) return; // Unassigned is the valid "always full brightness" mode.

            Transform sourceTransform = source.transform;
            if (sourceTransform == transform
                || transform.IsChildOf(sourceTransform)
                || sourceTransform.IsChildOf(transform))
            {
                return;
            }

            // Valid: the source sits on the mirrored Light itself (TrainLight.prefab keeps glass and SpotLight as siblings).
            if (_light != null && source.transform == _light.transform) return;

            Debug.Log(
                $"[VoidLightMaterialSync] '{name}': Brightness Source points to '{source.name}', " +
                "a DIFFERENT object that is neither this one nor its parent/child. The glow will follow " +
                "someone else's lamp: a lit item keeps black glass, an unlit one keeps glowing. " +
                "Fix the reference (for a prefab instance: right-click the field -> Revert).", this);
        }

        private void LateUpdate()
        {
            if (_renderers == null) return;

            // Pouched items are hidden by HeldItemBase; don't re-enable the glow behind its back.
            if (_ownerItem != null && _ownerItem.IsPouchedLocally)
            {
                for (int i = 0; i < _renderers.Length; i++)
                    if (_renderers[i] != null && _renderers[i].enabled) _renderers[i].enabled = false;
                return;
            }

            // Clamp so a misconfigured source (jitter amplitude > 1, negative intensity) can't go negative.
            float intensityRatio = Mathf.Max(0f, _brightnessSource.Value?.CurrentBrightnessFactor ?? 1f);
            bool lightOn = intensityRatio > 0f;

            for (int i = 0; i < _renderers.Length; i++)
            {
                Renderer renderer = _renderers[i];
                if (renderer == null) continue;

                // Zero emission alone still leaves a faint grey ghost of the glass, so hide it.
                if (renderer.enabled != lightOn) renderer.enabled = lightOn;
                if (!lightOn) continue;

                ApplyMaterial(renderer, intensityRatio);
            }
        }

        private void ApplyMaterial(Renderer renderer, float intensityRatio)
        {
            Color lightColor = _light.color;

            renderer.GetPropertyBlock(_propertyBlock);

            if (_syncBaseColor)
                _propertyBlock.SetColor(BaseColorId, lightColor);

            float emissiveScale = _emissiveIntensity * intensityRatio;
            Color emissive = new(
                lightColor.r * emissiveScale,
                lightColor.g * emissiveScale,
                lightColor.b * emissiveScale,
                lightColor.a);
            // SetVector, not SetColor: SetColor applies an sRGB->linear conversion to HDR values,
            // and this one is already linear. See:
            // https://issuetracker.unity3d.com/issues/materialpropertyblock-setcolor-ignores-hdr-colors-when-color-space-is-set-to-linear
            _propertyBlock.SetVector(EmissiveColorId, emissive);

            renderer.SetPropertyBlock(_propertyBlock);
        }
    }
}
