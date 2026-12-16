using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Tuning of the cab range finder's readout (lives on the Persecutor prefab, server only).</summary>
    [Serializable]
    public class PersecutorRangeReadoutSettings
    {
        [Header("Lag (the readout is a warning, not a ruler)")]
        [Tooltip("Far: the readout holds until the real distance drifts this far from it (rolled anew after each jump), m.")]
        public Vector2 FarLagMeters = new(20f, 100f);
        [Tooltip("Up close (0 m) the same drift range; lerps to the far range at PreciseBelowMeters.")]
        public Vector2 NearLagMeters = new(5f, 20f);
        [Tooltip("Closer than this the readout grows more precise toward NearLagMeters, m.")]
        [Min(1f)] public float PreciseBelowMeters = 200f;

        [Header("Anomalies: rare, strong false readings")]
        [Tooltip("Seconds between anomalies, rolled after each one.")]
        public Vector2 AnomalyIntervalSeconds = new(60f, 150f);
        [Tooltip("How long a false reading holds before the readout snaps back to the real distance, s.")]
        public Vector2 AnomalyHoldSeconds = new(2f, 4.5f);
        [Tooltip("Share of anomalies that show it much closer than it is; the rest show it much farther.")]
        [Range(0f, 1f)] public float FalseCloseChance = 0.6f;
        [Tooltip("False close: this fraction of the real distance, never below FalseCloseMinMeters.")]
        public Vector2 FalseCloseFraction = new(0.08f, 0.35f);
        [Min(0f)] public float FalseCloseMinMeters = 15f;
        [Tooltip("False far: the real distance plus this many meters.")]
        public Vector2 FalseFarExtraMeters = new(350f, 900f);
        [Tooltip("No anomaly closer than this: up close the instrument is trusted, m.")]
        [Min(0f)] public float AnomalyMinRealMeters = 40f;
    }

    /// <summary>
    /// Server-side reading of the cab range finder: holds the last value until the real distance drifts past a
    /// random lag (wide far, tighter up close), then jumps to it. Now and then an anomaly shows a strongly wrong
    /// distance for a few seconds and the next reading snaps back to the truth. Pure: the owner feeds distance and dt.
    /// </summary>
    public sealed class PersecutorRangeReadout
    {
        private readonly PersecutorRangeReadoutSettings _settings;
        private readonly System.Random _rng;

        private float _readout = -1f; // < 0: snap to the next real distance
        private float _lagT;          // 0..1 position inside the lag range, rolled per jump
        private float _nextAnomalyIn;
        private float _anomalyLeft;

        public PersecutorRangeReadout(PersecutorRangeReadoutSettings settings, System.Random rng)
        {
            _settings = settings ?? new PersecutorRangeReadoutSettings();
            _rng = rng ?? new System.Random();
            _nextAnomalyIn = Range(_settings.AnomalyIntervalSeconds);
        }

        public bool InAnomaly => _anomalyLeft > 0f;

        /// <summary>Forget the reading: the next tick shows the real distance at once.</summary>
        public void Reset()
        {
            _readout = -1f;
            _anomalyLeft = 0f;
        }

        public float Tick(float meters, float dt)
        {
            if (_anomalyLeft > 0f)
            {
                _anomalyLeft -= dt;
                if (_anomalyLeft > 0f) return _readout;
                return Jump(meters);
            }

            _nextAnomalyIn -= dt;
            if (_nextAnomalyIn <= 0f && _readout >= 0f && meters >= _settings.AnomalyMinRealMeters)
            {
                _nextAnomalyIn = Range(_settings.AnomalyIntervalSeconds);
                _anomalyLeft = Range(_settings.AnomalyHoldSeconds);
                _readout = FalseReading(meters);
                return _readout;
            }

            float closeness = Mathf.Clamp01(meters / _settings.PreciseBelowMeters);
            float lag = Mathf.Lerp(Mathf.Lerp(_settings.NearLagMeters.x, _settings.NearLagMeters.y, _lagT),
                                   Mathf.Lerp(_settings.FarLagMeters.x, _settings.FarLagMeters.y, _lagT), closeness);
            return _readout < 0f || Mathf.Abs(meters - _readout) >= lag ? Jump(meters) : _readout;
        }

        private float Jump(float meters)
        {
            _readout = meters;
            _lagT = (float)_rng.NextDouble();
            return _readout;
        }

        private float FalseReading(float meters)
        {
            if (_rng.NextDouble() < _settings.FalseCloseChance)
                return Mathf.Max(_settings.FalseCloseMinMeters, meters * Range(_settings.FalseCloseFraction));
            return meters + Range(_settings.FalseFarExtraMeters);
        }

        private float Range(Vector2 range) => Mathf.Lerp(range.x, Mathf.Max(range.x, range.y), (float)_rng.NextDouble());
    }
}
