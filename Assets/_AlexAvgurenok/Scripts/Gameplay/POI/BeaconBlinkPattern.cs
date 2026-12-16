using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    public enum BeaconBlinkMode
    {
        Steady,
        Pulse,
        DoublePulse,
        Custom,
        Flame
    }

    /// <summary>
    /// Pure math for the beacon rhythm. Deterministic: same time + seed = same result on every client,
    /// so no network traffic is needed to keep blinks in sync. 🔴
    /// </summary>
    [Serializable]
    public class BeaconBlinkPattern
    {
        [SerializeField, Tooltip("Steady = always lit. Pulse = one flash. DoublePulse = two quick flashes. Custom = pattern string. Flame = slow fire-like swell and sag (never dark).")]
        private BeaconBlinkMode _mode = BeaconBlinkMode.Pulse;

        [SerializeField, Min(0.05f), Tooltip("Full loop length in seconds. 3-6s reads as a real aviation beacon and forces the scout to actually watch.")]
        private float _cycleDuration = 4.5f;

        [SerializeField, Range(0.02f, 1f), Tooltip("Share of the cycle the lamp is lit. Small values = rare flash = higher reward for attention.")]
        private float _onFraction = 0.14f;

        [SerializeField, Tooltip("Intensity shape inside one flash. X = 0..1 across the ON window, Y = 0..1 brightness.")]
        private AnimationCurve _pulseShape = new(new Keyframe(0f, 0f), new Keyframe(0.25f, 1f), new Keyframe(1f, 0f));

        [SerializeField, Tooltip("Custom mode only. '#' = lit slot, any other character = dark slot. Length = number of slots per cycle.")]
        private string _customPattern = "#.#.......";

        [SerializeField, Range(0f, 1f), Tooltip("Flame only: the dimmest the lamp sags to (1 = no flicker).")]
        private float _flameFloor = 0.35f;

        [SerializeField, Min(0.05f), Tooltip("Flame only: main swell rate in Hz (a slow fire ~0.5-0.9; a faster, weaker octave rides on top).")]
        private float _flameHz = 0.7f;

        [Header("Fault")]
        [SerializeField, Tooltip("Beacon randomly dies for a few seconds. Deterministic across clients. Sells the 'nothing here works' vibe.")]
        private bool _faultsEnabled = true;

        [SerializeField, Min(1f), Tooltip("How often a fault roll happens, in seconds.")]
        private float _faultCheckPeriod = 20f;

        [SerializeField, Range(0f, 1f), Tooltip("Chance that a given roll produces a blackout.")]
        private float _faultChance = 0.2f;

        [SerializeField, Min(0f), Tooltip("How long a blackout lasts, in seconds.")]
        private float _faultDuration = 3f;

        public float CycleDuration => _cycleDuration;

        /// <summary>Returns lamp brightness 0..1 for the given absolute time.</summary>
        public float Evaluate(float time, float phaseOffset, int seed)
        {
            if (IsInFault(time, seed))
                return 0f;

            float cycle = Mathf.Repeat((time + phaseOffset) / Mathf.Max(_cycleDuration, 0.05f), 1f);

            return _mode switch
            {
                BeaconBlinkMode.Steady => 1f,
                BeaconBlinkMode.Pulse => EvaluateWindow(cycle, 0f, _onFraction),
                BeaconBlinkMode.DoublePulse => EvaluateDoublePulse(cycle),
                BeaconBlinkMode.Custom => EvaluateCustom(cycle),
                BeaconBlinkMode.Flame => EvaluateFlame(time + phaseOffset, seed),
                _ => 1f
            };
        }

        private float EvaluateDoublePulse(float cycle)
        {
            float half = _onFraction * 0.45f;
            float first = EvaluateWindow(cycle, 0f, half);
            float second = EvaluateWindow(cycle, half * 1.9f, half);
            return Mathf.Max(first, second);
        }

        private float EvaluateWindow(float cycle, float start, float length)
        {
            if (length <= 0f)
                return 0f;

            float local = cycle - start;
            if (local < 0f || local > length)
                return 0f;

            return Mathf.Clamp01(_pulseShape.Evaluate(local / length));
        }

        private float EvaluateCustom(float cycle)
        {
            if (string.IsNullOrEmpty(_customPattern))
                return 0f;

            int slotCount = _customPattern.Length;
            float slotLength = 1f / slotCount;
            int slot = Mathf.Clamp((int)(cycle * slotCount), 0, slotCount - 1);

            if (_customPattern[slot] != '#')
                return 0f;

            return EvaluateWindow(cycle, slot * slotLength, slotLength);
        }

        private float EvaluateFlame(float time, int seed) => Flame(time, seed, _flameFloor, _flameHz);

        /// <summary>Slow fire-like swell and sag, floor..1 (shop display lamps reuse it without a PoiBeacon).</summary>
        public static float Flame(float time, int seed, float floor, float hz)
        {
            float slow = ValueNoise(time * hz, seed);
            float fast = ValueNoise(time * hz * 2.9f, seed ^ 0x5bd1e995);
            float n = Mathf.Clamp01(slow * 0.75f + fast * 0.35f - 0.05f);
            return Mathf.Lerp(floor, 1f, n);
        }

        // Smooth 0..1 value noise over Hash01: deterministic on every client.
        private static float ValueNoise(float x, int seed)
        {
            int i = Mathf.FloorToInt(x);
            float f = x - i;
            f = f * f * (3f - 2f * f);
            return Mathf.Lerp(Hash01(i * 374761393 ^ seed), Hash01((i + 1) * 374761393 ^ seed), f);
        }

        private bool IsInFault(float time, int seed)
        {
            if (!_faultsEnabled || _faultDuration <= 0f)
                return false;

            float slot = time / _faultCheckPeriod;
            int index = Mathf.FloorToInt(slot);

            if (Hash01(index * 73856093 ^ seed) >= _faultChance)
                return false;

            return (slot - index) * _faultCheckPeriod < _faultDuration;
        }

        // Deterministic 0..1 noise, identical on every machine 🎲
        private static float Hash01(int value)
        {
            unchecked
            {
                uint x = (uint)value * 2654435761u;
                x ^= x >> 15;
                x *= 2246822519u;
                x ^= x >> 13;
                return (x & 0xFFFFFF) / 16777215f;
            }
        }
    }
}
