using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using Photon.Voice;
using Photon.Voice.Unity;
using System;
using UnityEngine;
using UnityEngine.Audio;

namespace Avgurenok.Core
{
    /// <summary>
    /// One remote voice (UnityVoiceClient's SpeakerPrefab). Gameplay (VoicePlayerAudioLink) decides
    /// how to color the voice; this component executes it on two very different audio engines.
    ///
    /// Desktop/editor: a regular AudioSource. Route = mixer group (VoiceDry / VoiceTrainEcho /
    /// VoiceSevered), occlusion = AudioLowPassFilter on this object.
    ///
    /// WebGL player: Photon plays voice in the browser's own AudioContext, bypassing Unity, and the
    /// web Unity mixer only does volume. So CreateAudioOut is replaced with IronMawWebVoiceOut and
    /// route, occlusion and 3D are native Web Audio nodes. Volume is mirrored by hand
    /// (Master x VoiceChat x route group x AudioListener.volume x per-player volume), otherwise
    /// neither settings sliders nor VoidDreadDirector snapshots would affect voice.
    ///
    /// Loudspeaker route: the megaphone recipe (MegaphoneVoiceSettings) runs as MegaphoneVoiceFilter on desktop and as
    /// Web Audio nodes on web; distance gain, air lowpass, horn directivity, echoes and travel delay are evaluated here
    /// every frame toward the local AudioListener (MegaphoneVoiceDistance), so the panner/rolloff only gives direction.
    ///
    /// Speaker.Update() is not virtual, so per-frame code lives in LateUpdate.
    /// </summary>
    [RequireComponent(typeof(AudioSource))]
    [DisallowMultipleComponent]
    public class IronMawVoiceSpeaker : Speaker, IVoiceSpeakerOutput
    {
        [Serializable]
        private struct WebRouteFx
        {
            [Tooltip("Low cut, Hz. Voice chat is already highpassed in the VoiceChat group.")]
            public float HighpassHz;
            [Tooltip("Route lowpass ceiling, Hz. Result = min(ceiling, occlusion).")]
            public float LowpassCapHz;
            [Tooltip("Short 'train car body' reverb, wet amount.")]
            [Range(0f, 1f)] public float WetShort;
            [Tooltip("Long 'void' reverb, wet amount.")]
            [Range(0f, 1f)] public float WetLong;
        }

        [Header("Mixer Groups (desktop / editor)")]
        [SerializeField, RequiredValue] private AudioMixerGroup _dryGroup;
        [SerializeField, RequiredValue] private AudioMixerGroup _trainEchoGroup;
        [Tooltip("Severed-link group: Pitch Shifter + SFX Reverb are set on it statically.")]
        [SerializeField, RequiredValue] private AudioMixerGroup _severedGroup;

        // CS0414: the web mirror fields below are read only in the WebGL player branch.
#pragma warning disable CS0414
        [Header("Web mirror of the mixer (WebGL player only)")]
        [SerializeField] private string _masterVolumeParam = "MasterVolume";
        [SerializeField] private string _voiceChatVolumeParam = "VoiceChatVolume";
        [SerializeField] private string _dryVolumeParam = "VoiceDryVolume";
        [SerializeField] private string _trainEchoVolumeParam = "VoiceTrainEchoVolume";
        [SerializeField] private string _severedVolumeParam = "VoiceSeveredVolume";

        [Tooltip("Browsers have no native Pitch Shifter, so severed relies on the frequency " +
                 "band and the long tail there.")]
        [SerializeField] private WebRouteFx _webDry = new() { HighpassHz = 120f, LowpassCapHz = 20000f, WetShort = 0f, WetLong = 0f };
        [SerializeField] private WebRouteFx _webTrainEcho = new() { HighpassHz = 160f, LowpassCapHz = 7000f, WetShort = 0.35f, WetLong = 0f };
        [SerializeField] private WebRouteFx _webSevered = new() { HighpassHz = 380f, LowpassCapHz = 20000f, WetShort = 0.05f, WetLong = 0.55f };
        [SerializeField] private WebRouteFx _webLoudspeaker = new() { HighpassHz = 200f, LowpassCapHz = 20000f, WetShort = 0f, WetLong = 0.05f };
        [SerializeField] private float _webRouteTimeConstant = 0.08f;
#pragma warning restore CS0414

        [Header("Loudspeaker (both engines)")]
        [Tooltip("Megaphone voice out of a Carrier loudspeaker's horns. Editable live on a speaker instance in Play Mode " +
                 "(desktop DSP); sign off the web sound only in a browser build.")]
        [SerializeField] private MegaphoneVoiceSettings _megaphone = MegaphoneVoiceSettings.Default;

        public string LobbyPlayerId => RemoteVoice?.VoiceInfo.UserData as string ?? string.Empty;

        public Transform Anchor => transform;

        private AudioSource _audioSource;
        private AudioLowPassFilter _lowPass;
        private VoiceRoute _route = VoiceRoute.Dry;
        private float _spatialBlend;
        private float _userVolume = 1f;
        private bool _audible = true;

        private float _lowpassTarget = 22000f;
        private float _lowpassSmoothing = 0.4f;

        private AudioListener _listener;
        private float _nextListenerSearch;

#if UNITY_WEBGL && !UNITY_EDITOR
        private IronMawWebVoiceOut _webOut;
#else
        private MegaphoneVoiceFilter _megaphoneFilter;
        private AudioRolloffMode _baseRolloff;
        private float _baseMaxDistance;
        [NoAutoStaticsCleanup] private static readonly AnimationCurve FlatRolloff = AnimationCurve.Constant(0f, 1f, 1f);
#endif

        protected override void Awake()
        {
            base.Awake();
            _audioSource = GetComponent<AudioSource>();
            _lowPass = GetComponent<AudioLowPassFilter>();
            if (_lowPass == null) _lowPass = gameObject.AddComponent<AudioLowPassFilter>();
            _lowPass.cutoffFrequency = _lowpassTarget;
#if !UNITY_WEBGL || UNITY_EDITOR
            // Added after the low-pass on purpose: filters run in component order, the megaphone must see the raw voice.
            _megaphoneFilter = gameObject.AddComponent<MegaphoneVoiceFilter>();
            _megaphoneFilter.Configure(_megaphone);
            _baseRolloff = _audioSource.rolloffMode;
            _baseMaxDistance = _audioSource.maxDistance;
#endif
            ApplyRouteDesktop();
        }

#if UNITY_EDITOR
        // Live tuning: edit _megaphone on a speaker instance in Play Mode.
        private void OnValidate()
        {
            if (Application.isPlaying && _megaphoneFilter != null) _megaphoneFilter.Configure(_megaphone);
        }
#endif

        /// <summary>Per-player volume from the voice mixer (0..1).</summary>
        public void SetUserVolume(float value01) => _userVolume = Mathf.Clamp01(value01);

        public void SetSpatialBlend(float blend01) => _spatialBlend = Mathf.Clamp01(blend01);

        public void SetAudible(bool audible) => _audible = audible;

        public void SetRoute(VoiceRoute route)
        {
            if (_route == route) return;
            _route = route;
            ApplyRouteDesktop();
        }

        public void SetLowpass(float cutoffHz, float transitionSeconds)
        {
            _lowpassTarget = Mathf.Clamp(cutoffHz, 10f, 22000f);
            _lowpassSmoothing = Mathf.Max(0.01f, transitionSeconds);
        }

        private void ApplyRouteDesktop()
        {
            var group = _route switch
            {
                VoiceRoute.TrainEcho => _trainEchoGroup,
                VoiceRoute.Severed => _severedGroup,
                _ => _dryGroup,
            };
            if (group != null) _audioSource.outputAudioMixerGroup = group;

#if !UNITY_WEBGL || UNITY_EDITOR
            // Loudspeaker rides the dry group: its colour is the megaphone chain, not a mixer effect.
            bool loud = _route == VoiceRoute.Loudspeaker;
            _megaphoneFilter.SetActive(loud);
            if (loud)
            {
                // Direction only: the distance law lives in MegaphoneVoiceDistance (applied inside the filter).
                _audioSource.rolloffMode = AudioRolloffMode.Custom;
                _audioSource.SetCustomCurve(AudioSourceCurveType.CustomRolloff, FlatRolloff);
                _audioSource.maxDistance = _megaphone.RangeMeters + 100f;
            }
            else
            {
                _audioSource.rolloffMode = _baseRolloff;
                _audioSource.maxDistance = _baseMaxDistance;
            }
#endif
        }

        /// <summary>Megaphone distance result toward the local listener; neutral when there is none yet.</summary>
        private MegaphoneVoiceDistance EvaluateLoudspeaker()
        {
            Vector3 listener = TryGetListener(out var l) ? l.transform.position : transform.position;
            return MegaphoneVoiceDistance.Evaluate(_megaphone, transform.position, transform.forward, listener);
        }

        private bool TryGetListener(out AudioListener listener)
        {
            if (_listener == null || !_listener.isActiveAndEnabled)
            {
                _listener = null;
                if (Time.unscaledTime >= _nextListenerSearch)
                {
                    _nextListenerSearch = Time.unscaledTime + 0.5f;
                    foreach (var candidate in FindObjectsByType<AudioListener>())
                        if (candidate.isActiveAndEnabled) { _listener = candidate; break; }
                }
            }
            listener = _listener;
            return listener != null;
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        protected override IAudioOut<float> CreateAudioOut()
        {
            _webOut = new IronMawWebVoiceOut(PlayDelayConfig, Logger);
            return _webOut;
        }

        private void LateUpdate()
        {
            if (_webOut == null || !IsLinked) return;

            var fx = _route switch
            {
                VoiceRoute.TrainEcho => _webTrainEcho,
                VoiceRoute.Severed => _webSevered,
                VoiceRoute.Loudspeaker => _webLoudspeaker,
                _ => _webDry,
            };

            float gain = ComputeWebGain();
            // Voice is outside Unity here, so the snapshot Master lowpass comes from the web mixer mirror.
            // setTargetAtTime with tau = transition/3 covers ~95% of the way in the transition time.
            float lowpass = Mathf.Min(fx.LowpassCapHz, _lowpassTarget, WebAudioMixerMirror.MasterLowpassHz);
            float lowpassTau = _lowpassSmoothing / 3f;

            if (_route == VoiceRoute.Loudspeaker)
            {
                if (!_webOut.IsMegaphoneConfigured) _webOut.ConfigureMegaphone(_megaphone);
                var d = EvaluateLoudspeaker();
                gain *= d.Gain;
                // The route lowpass doubles as air absorption (it sits after the megaphone, echoes included).
                lowpass = Mathf.Min(lowpass, d.LowpassHz);
                lowpassTau = 0.08f;
                _webOut.SetMegaphone(1f, d.DelaySeconds, d.Echo1, d.Echo2);
                _webOut.SetSpatial(_spatialBlend, _audioSource.minDistance, _audioSource.maxDistance, 0f);
            }
            else
            {
                _webOut.SetMegaphone(0f, 0f, 0f, 0f);
                _webOut.SetSpatial(_spatialBlend, _audioSource.minDistance, _audioSource.maxDistance);
            }

            _webOut.SetVolume(gain);
            _webOut.SetFilters(fx.HighpassHz, lowpass, lowpassTau);
            _webOut.SetReverb(fx.WetShort, fx.WetLong, _webRouteTimeConstant);

            if (_spatialBlend > 0f && TryGetListener(out var listener))
                _webOut.SetPose(transform.position, listener.transform);
        }

        private float ComputeWebGain()
        {
            if (AudioListener.pause || !_audible) return 0f;

            float gain = _userVolume * _audioSource.volume * AudioListener.volume;
            var mixer = _dryGroup != null ? _dryGroup.audioMixer : null;
            if (mixer == null) return gain;

            string routeParam = _route switch
            {
                VoiceRoute.TrainEcho => _trainEchoVolumeParam,
                VoiceRoute.Severed => _severedVolumeParam,
                _ => _dryVolumeParam,
            };
            return gain * DbParamToLinear(mixer, _masterVolumeParam)
                        * DbParamToLinear(mixer, _voiceChatVolumeParam)
                        * DbParamToLinear(mixer, routeParam);
        }

        private static float DbParamToLinear(AudioMixer mixer, string param)
        {
            if (string.IsNullOrEmpty(param) || !mixer.GetFloat(param, out float db)) return 1f;
            return db <= -79.9f ? 0f : Mathf.Pow(10f, db / 20f);
        }
#else
        private void LateUpdate()
        {
            if (_route == VoiceRoute.Loudspeaker) _megaphoneFilter.SetDistance(EvaluateLoudspeaker());
            _audioSource.spatialBlend = _spatialBlend;
            float volume = _audible ? _userVolume : 0f;
            if (!Mathf.Approximately(_audioSource.volume, volume))
                _audioSource.volume = volume;

            // Exponential smoothing: ~95% of the way in _lowpassSmoothing seconds.
            float current = _lowPass.cutoffFrequency;
            if (!Mathf.Approximately(current, _lowpassTarget))
            {
                float k = 1f - Mathf.Exp(-3f * Time.unscaledDeltaTime / _lowpassSmoothing);
                _lowPass.cutoffFrequency = Mathf.Abs(current - _lowpassTarget) < 1f
                    ? _lowpassTarget
                    : Mathf.Lerp(current, _lowpassTarget, k);
            }
        }
#endif
    }
}
