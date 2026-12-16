using Avgurenok.API;
using System;
using UnityEngine;
using UnityEngine.Audio;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The storm's wind howl, driven by PSXWeather.Storm (train-to-Persecutor gap): silent when the monster is
    /// far, loudest when it is close. Two 2D loops of one clip are crossfaded by the local listener's
    /// interior blend: open air is clean, inside the train it is quieter and heavily low-passed.
    /// Local presentation: every machine derives the same storm value. The low-pass is a real AudioLowPassFilter
    /// on desktop; WebAudioMixerMirror tags it for the nearest cutoff on Web.
    /// </summary>
    [RequireComponent(typeof(PSXWeather))]
    public class WeatherWindAudio : MonoBehaviour
    {
        [SerializeField, RequiredValue] private AudioClip _clip;
        [SerializeField] private AudioMixerGroup _group;

        [Tooltip("Loudness ceiling at full storm, outdoors.")]
        [SerializeField, Range(0f, 1f)] private float _volume = 1f;

        [Tooltip("Gain over Storm (0..1). Linear by default: farther = quieter, silent at 0.")]
        [SerializeField] private AnimationCurve _gainByStorm = AnimationCurve.Linear(0f, 0f, 1f, 1f);

        [Header("Inside the train")]
        [Tooltip("Loudness multiplier inside the train, relative to outdoors.")]
        [SerializeField, Range(0f, 1f)] private float _interiorGain = 0.6f;

        [Tooltip("Low-pass cutoff inside the train (Hz). Web snaps to the nearest WebAudioSourceTag level.")]
        [SerializeField, Range(200f, 5000f)] private float _interiorCutoffHz = 700f;

        [SerializeField, Min(0.2f)] private float _blendSmoothing = 1.6f;

        private const float SilentGain = 0.0005f;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private PSXWeather _weather;
        private AudioSource _outdoor;
        private AudioSource _indoor;
        private TrainAmbientAudio _trainAudio;
        private IDisposable _trainSubscription;
        private float _interiorBlend;

        private void Awake()
        {
            _weather = GetComponent<PSXWeather>();
            if (_clip == null)
            {
                Debug.LogError("[WeatherWindAudio] No wind clip assigned; wind disabled.", this);
                enabled = false;
                return;
            }

            _outdoor = CreateLoop("WindOutdoor", filtered: false);
            _indoor = CreateLoop("WindIndoor", filtered: true);
        }

        private void Start()
        {
            if (!enabled) return;
            _trainSubscription = _registry.Value.Slot<TrainAuthority>().Bind(t =>
            {
                _trainAudio = t.GetComponentInChildren<TrainAmbientAudio>(true);
                return () => _trainAudio = null;
            });
        }

        private void OnDestroy() => _trainSubscription?.Dispose();

        private void Update()
        {
            float target = _trainAudio != null && _trainAudio.HasLocalListener ? _trainAudio.InteriorBlend : 0f;
            _interiorBlend = Mathf.Lerp(_interiorBlend, target, 1f - Mathf.Exp(-_blendSmoothing * Time.deltaTime));

            float gain = _volume * Mathf.Max(0f, _gainByStorm.Evaluate(_weather.Storm));
            Apply(_outdoor, gain * (1f - _interiorBlend));
            Apply(_indoor, gain * _interiorBlend * _interiorGain);
        }

        private AudioSource CreateLoop(string objectName, bool filtered)
        {
            var go = new GameObject(objectName);
            go.transform.SetParent(transform, false);

            var source = go.AddComponent<AudioSource>();
            source.clip = _clip;
            source.outputAudioMixerGroup = _group;
            source.loop = true;
            source.playOnAwake = false;
            source.spatialBlend = 0f;
            source.dopplerLevel = 0f;
            source.volume = 0f;

            if (filtered)
            {
                var filter = go.AddComponent<AudioLowPassFilter>();
                filter.cutoffFrequency = _interiorCutoffHz;
            }

            source.Play();
            source.Pause();
            return source;
        }

        // Pause at silence so the idle loops cost no voice; the phase is kept.
        private static void Apply(AudioSource source, float gain)
        {
            source.volume = gain;
            bool silent = gain <= SilentGain;
            bool paused = !source.isPlaying;
            if (silent == paused) return;
            if (silent) source.Pause(); else source.UnPause();
        }
    }
}
