using UnityEngine;

namespace Avgurenok.UI
{
    /// <summary>
    /// Idle life for a piece of menu paper: a slow tilt about the piece's center plus a separate small drift,
    /// each from incommensurate sines with a per-piece phase, so neighbors never move in step and the loop never shows.
    /// Additive and invisible to other code: the offset is laid on just before the canvases render and taken off
    /// first thing next frame, so PaperSheetView, DOTween jolts and PaperCardInspector always read and write the rest pose.
    /// </summary>
    [DefaultExecutionOrder(-10000)]
    [RequireComponent(typeof(RectTransform))]
    public class PaperSway : MonoBehaviour
    {
        [Tooltip("How far the corners travel from the tilt, in canvas units: big sheets tilt less, small tags more.")]
        [SerializeField, Min(0f)] private float _cornerTravel = 6f;
        [Tooltip("Tilt cap in degrees (small pieces would otherwise spin visibly).")]
        [SerializeField, Min(0f)] private float _maxTilt = 1.1f;
        [Tooltip("Drift amplitude in canvas units (x = sideways, y = up and down).")]
        [SerializeField] private Vector2 _drift = new(2.5f, 4f);
        [Tooltip("Main tilt period in seconds; the drift and the second harmonic run on offset periods.")]
        [SerializeField, Min(1f)] private float _period = 7.5f;
        [Tooltip("Seconds for the sway to grow in after the piece appears (does not fight the entrance).")]
        [SerializeField, Min(0.01f)] private float _fadeIn = 2.6f;
        [Tooltip("Pieces shown together start swaying up to this many seconds apart, so they never wake up in step.")]
        [SerializeField, Min(0f)] private float _startSpread = 1.8f;

        private RectTransform _rect;
        private float _enabledAt;
        private float _delay;
        private float _phaseTilt, _phaseTilt2, _phaseX, _phaseY, _rate;

        private bool _applied;
        private Vector2 _restPosition, _appliedPosition;
        private Quaternion _restRotation, _appliedRotation;

        private void Awake()
        {
            _rect = (RectTransform)transform;
            // Pieces are all called "Sheet"/"Card": the parent name tells them apart, stable across rebuilds.
            uint h = 2166136261u;
            foreach (char c in (transform.parent != null ? transform.parent.name : "") + "/" + name) h = (h ^ c) * 16777619u;
            // Avalanche: FNV's low bytes of similar names stay correlated.
            h ^= h >> 16; h *= 0x85EBCA6Bu; h ^= h >> 13; h *= 0xC2B2AE35u; h ^= h >> 16;
            float Unit(int shift) => ((h >> shift) & 0xFF) / 255f;

            // Hashes can still cluster for the 4-6 pieces on screen; the desk order spreads them by the golden ratio:
            // neighbors start about 220 degrees apart in the swing and at well separated moments.
            int slot = transform.parent != null ? transform.parent.GetSiblingIndex() : 0;
            float Golden(float step, float jitter) => Mathf.Repeat(slot * step + jitter, 1f);
            const float Tau = Mathf.PI * 2f;
            _phaseTilt = Golden(0.618034f, 0.1f * Unit(0)) * Tau;
            _delay = Golden(0.381966f, 0.1f * Unit(8)) * _startSpread;
            _phaseTilt2 = Unit(16) * Tau;
            _phaseX = Unit(24) * Tau;
            _phaseY = Unit(4) * Tau;
            _rate = 0.8f + 0.4f * Unit(12); // +-20 % tempo per piece: pieces drift out of any relation fast
        }

        private void OnEnable()
        {
            _enabledAt = Time.unscaledTime;
            Canvas.willRenderCanvases += Apply;
        }

        private void OnDisable()
        {
            Canvas.willRenderCanvases -= Apply;
            Restore();
        }

        // Earliest Update of the frame: everyone else sees the rest pose.
        private void Update() => Restore();

        private void Restore()
        {
            if (!_applied) return;
            _applied = false;
            // Something wrote the transform after we laid the offset on (a layout pass, a reset): that is the new rest.
            if ((_rect.anchoredPosition - _appliedPosition).sqrMagnitude < 1e-6f) _rect.anchoredPosition = _restPosition;
            if (Quaternion.Angle(_rect.localRotation, _appliedRotation) < 1e-3f) _rect.localRotation = _restRotation;
        }

        // After every Update/LateUpdate and tween, right before the canvas batches are built.
        private void Apply()
        {
            if (_applied || _rect == null) return;

            // Own clock from the moment the piece appears: the opening pose is the designed spread, not whatever the wall clock gives.
            float age = Time.unscaledTime - _enabledAt - _delay;
            if (age <= 0f) return;
            float t = age * _rate;
            float w = Mathf.PI * 2f / _period;
            float weight = Mathf.SmoothStep(0f, 1f, age / _fadeIn);

            Vector2 size = _rect.rect.size;
            float halfDiagonal = Mathf.Max(1f, 0.5f * size.magnitude);
            float amplitude = Mathf.Min(_maxTilt, _cornerTravel / halfDiagonal * Mathf.Rad2Deg);
            // A slow swing with a faint faster harmonic: never a clean pendulum.
            float tilt = amplitude * weight * (0.8f * Mathf.Sin(w * t + _phaseTilt) + 0.2f * Mathf.Sin(w * 2.37f * t + _phaseTilt2));
            var drift = new Vector2(
                _drift.x * Mathf.Sin(w * 0.73f * t + _phaseX),
                _drift.y * (0.85f * Mathf.Sin(w * 1.31f * t + _phaseY) + 0.15f * Mathf.Sin(w * 2.9f * t + _phaseX))) * weight;

            _restPosition = _rect.anchoredPosition;
            _restRotation = _rect.localRotation;

            // Turn about the rect's center whatever the pivot: move the pivot so the center stays put.
            Quaternion swing = Quaternion.Euler(0f, 0f, tilt);
            Vector3 toCenter = _restRotation * Vector3.Scale(_rect.localScale, (Vector2.one * 0.5f - _rect.pivot) * size);
            Vector3 pivotShift = toCenter - swing * toCenter;

            _appliedPosition = _restPosition + drift + (Vector2)pivotShift;
            _appliedRotation = swing * _restRotation;
            _rect.anchoredPosition = _appliedPosition;
            _rect.localRotation = _appliedRotation;
            _applied = true;
        }
    }
}
