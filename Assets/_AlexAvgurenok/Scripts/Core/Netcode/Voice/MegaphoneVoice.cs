using System;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// Sound of a voice out of the Carrier loudspeaker (VoiceRoute.Loudspeaker). One recipe, two engines: the web build
    /// runs it as native Web Audio nodes (IronMawWebVoiceOut.jslib), desktop/editor as MegaphoneVoiceFilter
    /// (OnAudioFilterRead). Keep both in step when the chain changes.
    ///
    /// Chain ("Tone" is static, "Distance" is recomputed every frame toward the local listener):
    ///   voice -> highpass x2 (horns can't move lows) -> honk peak (horn throat) -> ring peak (metal diaphragm)
    ///         -> drive (asymmetric tanh table: the cheap amp clips, compresses and buzzes) + amp hiss
    ///         -> highpass (the asymmetric clip rectifies: removes the envelope thump it adds)
    ///         -> lowpass x2 (horn driver ceiling) -> feed-forward comb (hollow tube) -> output gain
    ///         -> sound travel delay -> [direct + two far echoes off the landscape] -> air lowpass -> distance gain
    /// </summary>
    [Serializable]
    public struct MegaphoneVoiceSettings
    {
        [Header("Tone")]
        [Tooltip("Band of the horn driver, Hz: steep highpass (two 2nd-order stages).")]
        public float BandLowHz;
        [Tooltip("Band of the horn driver, Hz: steep lowpass (two 2nd-order stages).")]
        public float BandHighHz;
        [Tooltip("Horn throat resonance ('honk'), Hz / dB / Q.")]
        public float HonkHz;
        public float HonkDb;
        public float HonkQ;
        [Tooltip("Narrow metallic ring of the diaphragm, Hz / dB / Q.")]
        public float RingHz;
        public float RingDb;
        public float RingQ;
        [Tooltip("Amp drive (tanh slope). 1 = clean, 4..8 = squashed and buzzing.")]
        [Range(1f, 16f)] public float Drive;
        [Tooltip("Asymmetric clipping bias: even harmonics of a cheap transistor amp.")]
        [Range(0f, 0.5f)] public float Asymmetry;
        [Tooltip("Amp hiss added after the drive, linear amplitude.")]
        [Range(0f, 0.05f)] public float Hiss;
        [Tooltip("Feed-forward comb (hollow tube): delay in ms and gain.")]
        public float CombMs;
        [Range(0f, 0.9f)] public float CombGain;
        [Tooltip("Level after the chain (the drive normalizes peaks to ~1).")]
        [Range(0f, 2f)] public float OutputGain;

        [Header("Distance")]
        [Tooltip("Audible range, m: the voice fades out over the last FadeMeters.")]
        public float RangeMeters;
        public float FadeMeters;
        [Tooltip("Inside this radius the level is capped (no blast in the face).")]
        public float NearMeters;
        [Tooltip("Meters past NearMeters where the level halves (1 / (1 + x / half)): a slow, flat-ish fall.")]
        public float HalfGainMeters;
        [Tooltip("Air absorption: lowpass at NearMeters and at RangeMeters (log-interpolated).")]
        public float AirLowpassNearHz;
        public float AirLowpassFarHz;
        [Tooltip("Directly behind the horns: level and lowpass scale (the horns beam forward).")]
        [Range(0f, 1f)] public float BehindGain;
        [Range(0.1f, 1f)] public float BehindLowpassScale;
        [Tooltip("Speed of sound, m/s (far listeners hear the voice late). 0 = no travel delay.")]
        public float SoundSpeed;
        [Tooltip("Travel delay cap, s (the delay lines are sized for it plus the echoes).")]
        public float MaxDelaySeconds;
        [Tooltip("Far echoes off the terrain: tap delays after the direct sound, s.")]
        public float EchoTap1Seconds;
        public float EchoTap2Seconds;
        [Tooltip("Echo level near the stand and at full range.")]
        [Range(0f, 1f)] public float EchoNear;
        [Range(0f, 1f)] public float EchoFar;
        [Tooltip("Echoes lose their highs, Hz.")]
        public float EchoLowpassHz;

        public static MegaphoneVoiceSettings Default => new()
        {
            BandLowHz = 420f, BandHighHz = 3600f,
            HonkHz = 1850f, HonkDb = 8f, HonkQ = 1.3f,
            RingHz = 3050f, RingDb = 4f, RingQ = 6f,
            Drive = 5f, Asymmetry = 0.18f, Hiss = 0.01f,
            CombMs = 0.55f, CombGain = 0.3f,
            OutputGain = 0.55f,

            RangeMeters = 350f, FadeMeters = 50f, NearMeters = 8f, HalfGainMeters = 140f,
            AirLowpassNearHz = 4500f, AirLowpassFarHz = 1700f,
            BehindGain = 0.5f, BehindLowpassScale = 0.55f,
            SoundSpeed = 343f, MaxDelaySeconds = 1.1f,
            EchoTap1Seconds = 0.26f, EchoTap2Seconds = 0.57f,
            EchoNear = 0.08f, EchoFar = 0.34f,
            EchoLowpassHz = 1500f,
        };

        /// <summary>Waveshaper table shared by both engines (Web Audio WaveShaperNode interpolates it linearly).</summary>
        public float[] BuildDriveCurve(int size = 2048)
        {
            var curve = new float[size];
            float d = Mathf.Max(1f, Drive);
            float bias = Asymmetry;
            double offset = Math.Tanh(d * bias);
            double top = Math.Tanh(d * (1f + bias)) - offset;
            double bottom = offset - Math.Tanh(d * (-1f + bias));
            for (int i = 0; i < size; i++)
            {
                double x = i * 2.0 / (size - 1) - 1.0;
                double y = Math.Tanh(d * (x + bias)) - offset; // zero in, zero out
                curve[i] = (float)(y >= 0 ? y / top : y / bottom);
            }
            return curve;
        }
    }

    /// <summary>Per-frame distance result toward the local listener.</summary>
    public readonly struct MegaphoneVoiceDistance
    {
        public readonly float Gain;
        public readonly float LowpassHz;
        public readonly float DelaySeconds;
        public readonly float Echo1;
        public readonly float Echo2;

        private MegaphoneVoiceDistance(float gain, float lowpassHz, float delaySeconds, float echo1, float echo2)
        {
            Gain = gain;
            LowpassHz = lowpassHz;
            DelaySeconds = delaySeconds;
            Echo1 = echo1;
            Echo2 = echo2;
        }

        public static MegaphoneVoiceDistance Evaluate(in MegaphoneVoiceSettings s, Vector3 hornPosition, Vector3 hornForward, Vector3 listener)
        {
            Vector3 toListener = listener - hornPosition;
            float d = toListener.magnitude;

            float gain = d <= s.NearMeters ? 1f : 1f / (1f + (d - s.NearMeters) / Mathf.Max(1f, s.HalfGainMeters));
            float fadeStart = s.RangeMeters - Mathf.Max(0.01f, s.FadeMeters);
            if (d > fadeStart) gain *= Mathf.SmoothStep(1f, 0f, (d - fadeStart) / Mathf.Max(0.01f, s.FadeMeters));

            float t = Mathf.InverseLerp(s.NearMeters, s.RangeMeters, d);
            float lowpass = Mathf.Exp(Mathf.Lerp(Mathf.Log(s.AirLowpassNearHz), Mathf.Log(s.AirLowpassFarHz), t));

            // 0 in front of the horns, 1 straight behind them. Close by, the stand is small next to the distance to
            // the listener's ears, so directivity fades in over the first meters (no flip when walking past the post).
            float behind = d > 0.01f ? 0.5f - 0.5f * Vector3.Dot(hornForward, toListener / d) : 0f;
            behind *= Mathf.InverseLerp(1f, 6f, d);
            gain *= Mathf.Lerp(1f, s.BehindGain, behind);
            lowpass *= Mathf.Lerp(1f, s.BehindLowpassScale, behind);

            float delay = s.SoundSpeed > 1f ? Mathf.Min(d / s.SoundSpeed, s.MaxDelaySeconds) : 0f;
            float echo = Mathf.Lerp(s.EchoNear, s.EchoFar, t);
            return new MegaphoneVoiceDistance(gain, lowpass, delay, echo * 0.6f, echo * 0.35f);
        }
    }
}
