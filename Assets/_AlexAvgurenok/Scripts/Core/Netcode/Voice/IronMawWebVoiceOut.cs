#if UNITY_WEBGL && !UNITY_EDITOR
using Photon.Voice;
using System.Runtime.InteropServices;

namespace Avgurenok.Core
{
    /// <summary>
    /// Remote voice output for the web build. Replaces Photon's WebAudioAudioOut with the same ring
    /// buffer mechanics (AudioWorklet + play position over a port) but its own node graph:
    ///
    ///   worklet → highpass → lowpass(occlusion) ─┬─ dry ──────────────┐
    ///                                             ├─ convolver short ─┤→ volume ─┬─ panner → spatial ─→ out
    ///                                             └─ convolver long ──┘          └─ flat ────────────→ out
    ///
    /// Not the Unity mixer: on web it only does group volume, and Photon voice bypasses Unity
    /// entirely (each voice has its own AudioContext). Web Audio gives Biquad/Convolver/Panner natively.
    ///
    /// Coordinates follow Photon: Unity is left-handed, Web Audio right-handed, so Y is mirrored
    /// (x, -y, z) for positions and orientation vectors.
    /// </summary>
    public sealed class IronMawWebVoiceOut : AudioOutDelayControl<float>
    {
        private const string LIB = "__Internal";

        [DllImport(LIB)] private static extern int IronMawVoiceOut_Start(int handle, int frequency, int channels, int bufferSamples);
        [DllImport(LIB)] private static extern int IronMawVoiceOut_GetOutPos(int handle);
        [DllImport(LIB)] private static extern void IronMawVoiceOut_Write(int handle, float[] data, int dataLength, int offsetSamples);
        [DllImport(LIB)] private static extern void IronMawVoiceOut_Stop(int handle);
        [DllImport(LIB)] private static extern void IronMawVoiceOut_SetVolume(int handle, double gain);
        [DllImport(LIB)] private static extern void IronMawVoiceOut_SetSpatial(int handle, double blend, double refDistance, double maxDistance, double rolloff);
        [DllImport(LIB)] private static extern void IronMawVoiceOut_SetPose(int handle,
            double px, double py, double pz,
            double lx, double ly, double lz,
            double fx, double fy, double fz,
            double ux, double uy, double uz);
        [DllImport(LIB)] private static extern void IronMawVoiceOut_SetFilters(int handle, double highpassHz, double lowpassHz, double timeConstant);
        [DllImport(LIB)] private static extern void IronMawVoiceOut_SetReverb(int handle, double wetShort, double wetLong, double timeConstant);

        [DllImport(LIB)] private static extern void IronMawVoiceOut_ConfigureMegaphone(int handle,
            double bandLowHz, double bandHighHz, double honkHz, double honkDb, double honkQ,
            double ringHz, double ringDb, double ringQ, float[] curve, int curveLength, double hiss,
            double combSeconds, double combGain, double outputGain, double echoTap1, double echoTap2, double echoLowpassHz);
        [DllImport(LIB)] private static extern void IronMawVoiceOut_SetMegaphone(int handle, double mix, double delaySeconds, double echo1, double echo2);

        private static int s_handleCounter;

        private int _handle;
        private int _frequency;
        private int _channels;
        private int _bufferSamples;

        // Last sent values, to skip per-frame interop calls when nothing changed.
        private double _volume = -1;
        private double _spatialBlend = -1, _refDistance = -1, _maxDistance = -1, _rolloff = -1;
        private double _highpass = -1, _lowpass = -1;
        private double _wetShort = -1, _wetLong = -1;
        private double _megaMix = -1, _megaDelay = -1, _megaEcho1 = -1, _megaEcho2 = -1;
        private bool _megaConfigured;

        public IronMawWebVoiceOut(PlayDelayConfig playDelayConfig, ILogger logger)
            : base(false, playDelayConfig, logger, "[PV] [IronMaw] WebVoiceOut", true)
        {
        }

        public override long OutPos => IronMawVoiceOut_GetOutPos(_handle);

        public override void OutCreate(int frequency, int channels, int bufferSamples)
        {
            _frequency = frequency;
            _channels = channels;
            _bufferSamples = bufferSamples;
        }

        public override void OutStart()
        {
            _handle = ++s_handleCounter;
            IronMawVoiceOut_Start(_handle, _frequency, _channels, _bufferSamples);

            // The new graph starts with defaults; reset the cache so the next Set* goes through.
            _volume = _spatialBlend = _refDistance = _maxDistance = -1;
            _highpass = _lowpass = _wetShort = _wetLong = -1;
            _rolloff = _megaMix = _megaDelay = _megaEcho1 = _megaEcho2 = -1;
            _megaConfigured = false;
        }

        public override void OutWrite(float[] data, int offsetSamples) =>
            IronMawVoiceOut_Write(_handle, data, data.Length, offsetSamples);

        public override void Stop()
        {
            base.Stop();
            IronMawVoiceOut_Stop(_handle);
        }

        public void SetVolume(float gain)
        {
            if (_volume == gain) return;
            _volume = gain;
            IronMawVoiceOut_SetVolume(_handle, gain);
        }

        public void SetSpatial(float blend01, float refDistance, float maxDistance, float rolloff = 1f)
        {
            if (_spatialBlend == blend01 && _refDistance == refDistance && _maxDistance == maxDistance && _rolloff == rolloff) return;
            _spatialBlend = blend01;
            _refDistance = refDistance;
            _maxDistance = maxDistance;
            _rolloff = rolloff;
            IronMawVoiceOut_SetSpatial(_handle, blend01, refDistance, maxDistance, rolloff);
        }

        public bool IsMegaphoneConfigured => _megaConfigured;

        /// <summary>Static megaphone tone; once per stream (OutStart resets it) or after a settings change.</summary>
        public void ConfigureMegaphone(in MegaphoneVoiceSettings s)
        {
            _megaConfigured = true;
            float[] curve = s.BuildDriveCurve();
            IronMawVoiceOut_ConfigureMegaphone(_handle, s.BandLowHz, s.BandHighHz, s.HonkHz, s.HonkDb, s.HonkQ,
                s.RingHz, s.RingDb, s.RingQ, curve, curve.Length, s.Hiss, s.CombMs * 0.001, s.CombGain, s.OutputGain,
                s.EchoTap1Seconds, s.EchoTap2Seconds, s.EchoLowpassHz);
        }

        /// <summary>Per frame. Small changes are skipped: the delay glides in JS anyway.</summary>
        public void SetMegaphone(float mix, float delaySeconds, float echo1, float echo2)
        {
            if (_megaMix == mix && System.Math.Abs(_megaDelay - delaySeconds) < 0.004
                && System.Math.Abs(_megaEcho1 - echo1) < 0.005 && System.Math.Abs(_megaEcho2 - echo2) < 0.005) return;
            _megaMix = mix;
            _megaDelay = delaySeconds;
            _megaEcho1 = echo1;
            _megaEcho2 = echo2;
            IronMawVoiceOut_SetMegaphone(_handle, mix, delaySeconds, echo1, echo2);
        }

        public void SetPose(UnityEngine.Vector3 source, UnityEngine.Transform listener)
        {
            var l = listener.position;
            var f = listener.forward;
            var u = listener.up;
            IronMawVoiceOut_SetPose(_handle,
                source.x, -source.y, source.z,
                l.x, -l.y, l.z,
                f.x, -f.y, f.z,
                u.x, -u.y, u.z);
        }

        public void SetFilters(float highpassHz, float lowpassHz, float timeConstant)
        {
            if (_highpass == highpassHz && _lowpass == lowpassHz) return;
            _highpass = highpassHz;
            _lowpass = lowpassHz;
            IronMawVoiceOut_SetFilters(_handle, highpassHz, lowpassHz, timeConstant);
        }

        public void SetReverb(float wetShort, float wetLong, float timeConstant)
        {
            if (_wetShort == wetShort && _wetLong == wetLong) return;
            _wetShort = wetShort;
            _wetLong = wetLong;
            IronMawVoiceOut_SetReverb(_handle, wetShort, wetLong, timeConstant);
        }
    }
}
#endif
