using System;
using UnityEngine;
using UnityEngine.UI;
using VolumetricFogAndMist2;

namespace Avgurenok.Gameplay
{
    [Serializable]
    public class OperatorViewStyle
    {
        [Tooltip("Fog density change while operating, percent (-40 = 40% thinner). Volume and distant fog both.")]
        [Range(-100f, 100f)] public float FogDensityPercent = -40f;
        [Tooltip("Peak darkness of the blink that hides the fog change (0..1).")]
        [Range(0f, 1f)] public float BlinkDarkness = 0.75f;
        [Tooltip("Seconds to reach the blink peak; the fog switches there.")]
        [Min(0.01f)] public float BlinkIn = 0.08f;
        [Tooltip("Seconds back to clear after the peak.")]
        [Min(0.01f)] public float BlinkOut = 0.3f;
    }

    /// <summary>
    /// Local operator's view change (harpoon gunner): a short dark blink, and at its peak the fog thins so the gunner
    /// sees farther. Leaving blinks the fog back. The blink is a HUD canvas layer below every HUD element
    /// (<see cref="HudOrder.OperatorBlink"/>). Owned and ticked by StationOperatorController.
    /// </summary>
    public class OperatorViewFX
    {
        private readonly OperatorViewStyle _style;
        private readonly Camera _camera;
        private Image _blink;
        private bool _wantThin;
        private bool _fogThin;
        private float _blinkTime = -1f;

        public OperatorViewFX(OperatorViewStyle style, Camera camera)
        {
            _style = style;
            _camera = camera;
        }

        public void SetOperating(bool operating)
        {
            if (operating == _wantThin) return;
            _wantThin = operating;
            _blinkTime = 0f;
        }

        public void Tick(float deltaTime)
        {
            if (_blinkTime >= 0f)
            {
                _blinkTime += deltaTime;
                if (_blinkTime >= _style.BlinkIn) _fogThin = _wantThin;
                float total = _style.BlinkIn + _style.BlinkOut;
                float k = _blinkTime < _style.BlinkIn
                    ? _blinkTime / _style.BlinkIn
                    : 1f - Mathf.Clamp01((_blinkTime - _style.BlinkIn) / _style.BlinkOut);
                SetBlink(k * _style.BlinkDarkness);
                if (_blinkTime >= total) _blinkTime = -1f;
            }
            // Every frame: the fog volume is recreated on restart and binds late.
            ApplyFog(_fogThin ? Mathf.Max(0f, 1f + _style.FogDensityPercent * 0.01f) : 1f);
        }

        /// <summary>Immediate restore (player torn down).</summary>
        public void Dispose()
        {
            _wantThin = _fogThin = false;
            _blinkTime = -1f;
            ApplyFog(1f);
            if (_blink != null) UnityEngine.Object.Destroy(_blink.canvas.gameObject);
            _blink = null;
        }

        private static void ApplyFog(float multiplier)
        {
            var fogs = VolumetricFog.volumetricFogs;
            for (int i = 0; i < fogs.Count; i++)
                if (fogs[i] != null) fogs[i].densityMultiplier = multiplier;
        }

        private void SetBlink(float alpha)
        {
            if (_blink == null)
            {
                if (alpha <= 0f || _camera == null) return;
                _blink = BuildBlink(_camera);
            }
            _blink.color = new Color(0f, 0f, 0f, alpha);
            _blink.enabled = alpha > 0f;
        }

        private static Image BuildBlink(Camera camera)
        {
            RectTransform root = HudCanvas.CreateLayer(camera, "[OperatorBlink]", HudOrder.OperatorBlink, pixelPerfect: false);
            var go = new GameObject("Blink", typeof(RectTransform)) { layer = root.gameObject.layer };
            go.transform.SetParent(root, false);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            var image = go.AddComponent<Image>();
            image.raycastTarget = false;
            return image;
        }
    }
}
