#if !UNITY_WEBGL || UNITY_EDITOR
using System;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// Desktop/editor half of the megaphone voice (see MegaphoneVoiceSettings for the chain): a DSP filter on the
    /// voice AudioSource, after its AudioLowPassFilter. The web build has no OnAudioFilterRead (Photon plays voice
    /// outside Unity there), so it runs the same recipe as Web Audio nodes in IronMawWebVoiceOut.jslib.
    ///
    /// Main thread: Configure (static tone, builds coefficients, swaps one reference) and SetDistance/SetActive
    /// (volatile targets). Audio thread: smooths every target per sample, so nothing zips or clicks. While inactive and
    /// faded out it passes audio through untouched; entering again clears the delay lines (no stale words).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MegaphoneVoiceFilter : MonoBehaviour
    {
        private const int MaxChannels = 8;
        private const int CombSize = 256;

        private sealed class Tone
        {
            public Biquad Hp, Lp, Honk, Ring;
            public float[] Curve;
            public float Hiss;
            public int CombSamples;
            public float CombGain;
            public float OutputGain;
            public float EchoTap1Samples, EchoTap2Samples;
            public float EchoLowpassK;
        }

        private struct Biquad
        {
            public float B0, B1, B2, A1, A2;

            public static Biquad LowPass(float hz, float q, float rate) => Make(hz, q, rate, 0f, 0);
            public static Biquad HighPass(float hz, float q, float rate) => Make(hz, q, rate, 0f, 1);
            public static Biquad Peak(float hz, float q, float db, float rate) => Make(hz, q, rate, db, 2);

            // RBJ cookbook, the same responses as Web Audio's BiquadFilterNode.
            private static Biquad Make(float hz, float q, float rate, float db, int kind)
            {
                double w = 2.0 * Math.PI * Mathf.Clamp(hz, 10f, rate * 0.49f) / rate;
                double cos = Math.Cos(w), alpha = Math.Sin(w) / (2.0 * Math.Max(0.05, q));
                double b0, b1, b2, a0, a1, a2;
                switch (kind)
                {
                    case 0: b1 = 1 - cos; b0 = b2 = b1 / 2; a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha; break;
                    case 1: b1 = -(1 + cos); b0 = b2 = (1 + cos) / 2; a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha; break;
                    default:
                        double a = Math.Pow(10.0, db / 40.0);
                        b0 = 1 + alpha * a; b1 = -2 * cos; b2 = 1 - alpha * a;
                        a0 = 1 + alpha / a; a1 = -2 * cos; a2 = 1 - alpha / a;
                        break;
                }
                return new Biquad
                {
                    B0 = (float)(b0 / a0), B1 = (float)(b1 / a0), B2 = (float)(b2 / a0),
                    A1 = (float)(a1 / a0), A2 = (float)(a2 / a0),
                };
            }
        }

        // Transposed direct form II state.
        private struct BiquadState
        {
            private float _z1, _z2;

            public float Run(in Biquad c, float x)
            {
                float y = c.B0 * x + _z1;
                _z1 = c.B1 * x - c.A1 * y + _z2;
                _z2 = c.B2 * x - c.A2 * y;
                return y;
            }
        }

        private struct ChannelState
        {
            public BiquadState Hp1, Hp2, Honk, Ring, PostHp, Lp1, Lp2, Air;
            public float EchoLp;
            public float[] Comb;
            public float[] Delay;
        }

        private float _rate;
        private Tone _tone;
        private ChannelState[] _channels;
        private int _delayMask;
        private int _write;
        private uint _noise = 0x9E3779B9u;

        private volatile bool _active;
        private volatile float _gainTarget = 1f, _lowpassTarget = 4000f, _delayTarget, _echo1Target, _echo2Target;

        // Audio-thread smoothed values.
        private float _mix, _gain = 1f, _delaySamples, _echo1, _echo2, _airHz = 4000f;
        private Biquad _air;

        private void Awake()
        {
            _rate = AudioSettings.outputSampleRate;
            _air = Biquad.LowPass(_airHz, 0.7071f, _rate);
        }

        /// <summary>Static tone. Main thread; allocates (call on route entry or settings change, not per frame).</summary>
        public void Configure(in MegaphoneVoiceSettings s)
        {
            if (_rate <= 0f) Awake(); // edit-mode tools (offline render) get no Awake
            float rate = _rate;
            var tone = new Tone
            {
                Hp = Biquad.HighPass(s.BandLowHz, 0.7071f, rate),
                Lp = Biquad.LowPass(s.BandHighHz, 0.7071f, rate),
                Honk = Biquad.Peak(s.HonkHz, s.HonkQ, s.HonkDb, rate),
                Ring = Biquad.Peak(s.RingHz, s.RingQ, s.RingDb, rate),
                Curve = s.BuildDriveCurve(),
                Hiss = s.Hiss,
                CombSamples = Mathf.Clamp(Mathf.RoundToInt(s.CombMs * 0.001f * rate), 1, CombSize - 1),
                CombGain = s.CombGain,
                OutputGain = s.OutputGain,
                EchoTap1Samples = s.EchoTap1Seconds * rate,
                EchoTap2Samples = s.EchoTap2Seconds * rate,
                EchoLowpassK = 1f - Mathf.Exp(-2f * Mathf.PI * s.EchoLowpassHz / rate),
            };

            int need = Mathf.CeilToInt((s.MaxDelaySeconds + Mathf.Max(s.EchoTap1Seconds, s.EchoTap2Seconds) + 0.05f) * rate) + 4;
            if (_channels == null || _delayMask + 1 < need)
            {
                int size = Mathf.NextPowerOfTwo(need);
                var channels = new ChannelState[MaxChannels];
                for (int i = 0; i < MaxChannels; i++)
                    channels[i] = new ChannelState { Comb = new float[CombSize], Delay = new float[size] };
                // Swap mask and buffers together while silent: the audio thread reads them under _tone == null.
                _tone = null;
                _channels = channels;
                _delayMask = size - 1;
                _write = 0;
            }
            _tone = tone;
        }

        public void SetActive(bool active) => _active = active;

        public void SetDistance(in MegaphoneVoiceDistance d)
        {
            _gainTarget = d.Gain;
            _lowpassTarget = d.LowpassHz;
            _delayTarget = d.DelaySeconds;
            _echo1Target = d.Echo1;
            _echo2Target = d.Echo2;
        }

        private void OnAudioFilterRead(float[] data, int channels)
        {
            var tone = _tone;
            var states = _channels;
            if (tone == null || states == null || channels <= 0) return;

            bool active = _active;
            float mixTarget = active ? 1f : 0f;
            if (_mix <= 0f && !active) return;

            if (_mix <= 0f) ResetLines(states);

            channels = Mathf.Min(channels, MaxChannels);
            int frames = data.Length / channels;
            float rate = _rate;

            // Per-sample one-pole smoothing constants.
            float kMix = 1f - Mathf.Exp(-1f / (0.03f * rate));
            float kGain = 1f - Mathf.Exp(-1f / (0.06f * rate));
            float kDelay = 1f - Mathf.Exp(-1f / (0.25f * rate));

            // Air lowpass moves per block (coefficients are not cheap per sample).
            float airTarget = Mathf.Clamp(_lowpassTarget, 200f, rate * 0.45f);
            float blockK = 1f - Mathf.Exp(-frames / (0.08f * rate));
            float air = _airHz + (airTarget - _airHz) * blockK;
            if (Mathf.Abs(air - _airHz) > _airHz * 0.005f) { _airHz = air; _air = Biquad.LowPass(air, 0.7071f, rate); }

            float gainTarget = _gainTarget;
            float delayTarget = _delayTarget * rate;
            float e1Target = _echo1Target, e2Target = _echo2Target;
            float[] curve = tone.Curve;
            int curveLast = curve.Length - 1;
            int mask = _delayMask;

            for (int f = 0; f < frames; f++)
            {
                _mix += (mixTarget - _mix) * kMix;
                _gain += (gainTarget - _gain) * kGain;
                _delaySamples += (delayTarget - _delaySamples) * kDelay;
                _echo1 += (e1Target - _echo1) * kGain;
                _echo2 += (e2Target - _echo2) * kGain;

                _noise ^= _noise << 13; _noise ^= _noise >> 17; _noise ^= _noise << 5;
                float hiss = ((_noise & 0xFFFF) / 32767.5f - 1f) * tone.Hiss;

                int combWrite = _write & (CombSize - 1);
                int combRead = (_write - tone.CombSamples) & (CombSize - 1);

                for (int ch = 0; ch < channels; ch++)
                {
                    int i = f * channels + ch;
                    float x = data[i];
                    ref var st = ref states[ch];

                    float v = st.Hp1.Run(tone.Hp, x);
                    v = st.Hp2.Run(tone.Hp, v);
                    v = st.Honk.Run(tone.Honk, v);
                    v = st.Ring.Run(tone.Ring, v);

                    // WaveShaperNode semantics: clamp to [-1, 1], linear interpolation in the table.
                    float pos = (Mathf.Clamp(v, -1f, 1f) + 1f) * 0.5f * curveLast;
                    int idx = Mathf.Min((int)pos, curveLast - 1);
                    float frac = pos - idx;
                    v = curve[idx] + (curve[idx + 1] - curve[idx]) * frac + hiss;
                    v = st.PostHp.Run(tone.Hp, v); // asymmetric clipping rectifies: kill the envelope thump it adds below the band

                    v = st.Lp1.Run(tone.Lp, v);
                    v = st.Lp2.Run(tone.Lp, v);

                    st.Comb[combWrite] = v;
                    v = (v + tone.CombGain * st.Comb[combRead]) * tone.OutputGain;

                    st.Delay[_write & mask] = v;
                    float direct = ReadDelay(st.Delay, mask, _delaySamples);
                    float echo = ReadDelay(st.Delay, mask, _delaySamples + tone.EchoTap1Samples) * _echo1
                               + ReadDelay(st.Delay, mask, _delaySamples + tone.EchoTap2Samples) * _echo2;
                    st.EchoLp += (echo - st.EchoLp) * tone.EchoLowpassK;

                    float y = st.Air.Run(_air, direct + st.EchoLp) * _gain;
                    data[i] = x + (y - x) * _mix;
                }
                _write++;
            }
        }

        private float ReadDelay(float[] line, int mask, float delaySamples)
        {
            float pos = _write - Mathf.Max(1f, delaySamples); // >= 1: the next slot is not written yet
            int i0 = Mathf.FloorToInt(pos);
            float frac = pos - i0;
            float a = line[i0 & mask];
            float b = line[(i0 + 1) & mask];
            return a + (b - a) * frac;
        }

        private void ResetLines(ChannelState[] states)
        {
            for (int i = 0; i < states.Length; i++)
            {
                ref var st = ref states[i];
                Array.Clear(st.Delay, 0, st.Delay.Length);
                Array.Clear(st.Comb, 0, st.Comb.Length);
                st.Hp1 = st.Hp2 = st.Honk = st.Ring = st.PostHp = st.Lp1 = st.Lp2 = st.Air = default;
                st.EchoLp = 0f;
            }
            // Start at the current distance: no glide from zero delay when stepping up to the mic.
            _delaySamples = _delayTarget * _rate;
            _gain = _gainTarget;
            _echo1 = _echo1Target;
            _echo2 = _echo2Target;
        }
    }
}
#endif
