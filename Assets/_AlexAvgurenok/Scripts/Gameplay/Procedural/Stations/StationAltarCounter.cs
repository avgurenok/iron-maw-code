using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The giant drum counter behind a station's altar well (Hall_PlatformAltar). Shows a signed value: the leftmost
    /// sign drum turns "+" or "-" into the window, the digit drums show the magnitude like the cab odometer (the lowest
    /// turns continuously, each higher one rolls over the last unit before a carry, Odometer.DrumPosition).
    /// AltarMoneyDisplay feeds it the crew's money, which go negative under death debt. Rolls slower than the
    /// odometer: a heavy machine counting. All drums are 10-sided (36 degrees per face) and the FBX pose shows "0" / "+";
    /// the sign drum carries "-" on the opposite face (180 degrees), blank faces between.
    /// StationKitBuilder fills _drums from *_Drum_x1.._Drum_x10000_Pivot and _signDrum from *_Drum_Sign_Pivot.
    /// </summary>
    [DisallowMultipleComponent]
    public class StationAltarCounter : MonoBehaviour
    {
        [Tooltip("Digit drum pivots from the lowest digit to the highest.")]
        [SerializeField] private Transform[] _drums = Array.Empty<Transform>();
        [Tooltip("Sign drum pivot: \"+\" at rest, \"-\" half a turn away.")]
        [SerializeField] private Transform _signDrum;

        [Header("Drum Geometry")]
        [Tooltip("Drum rotation axis in its LOCAL space. Blender local +Y maps to Unity local +Z with the sign flipped by the axis mirror, " +
                 "so +36 deg about +Z brings the next digit up into the window (checked against the mesh UVs).")]
        [SerializeField] private Vector3 _localAxis = Vector3.forward;
        [Tooltip("Degrees per digit (10 faces = 36). The sign sets the roll direction.")]
        [SerializeField] private float _degreesPerDigit = 36f;

        [Header("Rolling")]
        [Tooltip("Catch-up rate of the shown value (1/s). The cab odometer uses 12; the altar is a slow, heavy machine.")]
        [SerializeField, Range(0.1f, 30f)] private float _rollRate = 0.5f;
        [Tooltip("Minimum roll speed of the lowest drum (digits/s), so the last units don't crawl.")]
        [SerializeField, Min(0.05f)] private float _minDigitsPerSecond = 1f;
        [Tooltip("Sign drum turn speed, faces/s (5 faces from \"+\" to \"-\").")]
        [SerializeField, Min(0.1f)] private float _signFacesPerSecond = 4f;

        private const int DigitsPerDrum = 10;
        private const float MinusFace = 5f;

        private Quaternion[] _restRotations = Array.Empty<Quaternion>();
        private Quaternion _signRest;
        private double _value;
        private double _shown;
        private float _signFace;

        /// <summary>Target value (whole units, signed).</summary>
        public double Value => _value;

        /// <summary>What the drums show right now (fractional while rolling).</summary>
        public double ShownValue => _shown;

        /// <summary>Largest magnitude the digit drums can show.</summary>
        public double MaxMagnitude => Math.Pow(DigitsPerDrum, _drums.Length) - 1d;

        private void Awake()
        {
            _restRotations = new Quaternion[_drums.Length];
            for (int i = 0; i < _drums.Length; i++)
                if (_drums[i] != null) _restRotations[i] = _drums[i].localRotation;
            if (_signDrum != null) _signRest = _signDrum.localRotation;
            else Debug.LogError($"[{nameof(StationAltarCounter)}] {name}: no sign drum, negative balances read as positive.", this);

            ApplyDrums();
        }

        /// <summary>Sets the counter. instant = jump (late join, station spawn) instead of rolling to it.</summary>
        public void SetValue(double value, bool instant = false)
        {
            double max = MaxMagnitude;
            _value = Math.Clamp(Math.Floor(value), -max, max);
            if (!instant) return;

            _shown = _value;
            _signFace = TargetSignFace();
            ApplyDrums();
        }

        private void Update()
        {
            if (_shown == _value && _signFace == TargetSignFace()) return;

            if (_shown != _value)
            {
                double diff = _value - _shown;
                double step = Math.Max(Math.Abs(diff) * TrainSpringMath.ExpSmoothFactor(_rollRate, Time.deltaTime),
                    _minDigitsPerSecond * Time.deltaTime);
                _shown = Math.Abs(diff) <= step ? _value : _shown + Math.Sign(diff) * step;
            }
            _signFace = Mathf.MoveTowards(_signFace, TargetSignFace(), _signFacesPerSecond * Time.deltaTime);
            ApplyDrums();
        }

        // Follows the rolling value, so the sign turns as the digits pass zero.
        private float TargetSignFace() => _shown < 0d ? MinusFace : 0f;

        private void ApplyDrums()
        {
            double magnitude = Math.Abs(_shown);
            double place = 1d; // 10^i
            for (int i = 0; i < _drums.Length; i++, place *= DigitsPerDrum)
            {
                if (_drums[i] == null) continue;

                float digit = (float)Odometer.DrumPosition(magnitude, place);
                _drums[i].localRotation = _restRotations[i] * Quaternion.AngleAxis(digit * _degreesPerDigit, _localAxis);
            }
            if (_signDrum != null)
                _signDrum.localRotation = _signRest * Quaternion.AngleAxis(_signFace * _degreesPerDigit, _localAxis);
        }
    }
}
