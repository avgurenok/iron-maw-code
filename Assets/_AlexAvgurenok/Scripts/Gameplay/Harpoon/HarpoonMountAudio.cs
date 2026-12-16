using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Every sound hook of the installed harpoon launcher. One-shots go through IAudioWriteService at a world point
    /// (SFXType.None = silent, so empty slots are safe). Turning and reeling are loops on the launcher's own
    /// AudioSources (built by the prefab builder, like ThrottleLever's), faded by how fast the gun turns and whether
    /// the winch runs. Played on every machine from the same state changes, so everyone hears the same thing.
    /// </summary>
    [Serializable]
    public class HarpoonMountAudio
    {
        [Header("One-shots")]
        [SerializeField] private SFXType _installed = SFXType.None;
        [SerializeField] private SFXType _dismantled = SFXType.None;
        [SerializeField] private SFXType _grab = SFXType.None;
        [SerializeField] private SFXType _release = SFXType.None;
        [SerializeField] private SFXType _fire = SFXType.None;
        [SerializeField] private SFXType _dryFire = SFXType.None;
        [SerializeField] private SFXType _impactHard = SFXType.None;
        [SerializeField] private SFXType _impactFlesh = SFXType.None;
        [SerializeField] private SFXType _reelStart = SFXType.None;
        [Tooltip("The harpoon seats back in the cannon.")]
        [SerializeField] private SFXType _docked = SFXType.None;
        [SerializeField, Range(0f, 1f)] private float _volume = 0.9f;
        [SerializeField, Min(0.1f)] private float _minDistance = 2f;
        [SerializeField, Min(1f)] private float _maxDistance = 45f;

        [Header("Loops (sources on the prefab)")]
        [Tooltip("Turning the gun (A/D). Volume follows the turn speed.")]
        [SerializeField] private AudioSource _turnSource;
        [SerializeField] private SFXType _turnLoop = SFXType.None;
        [SerializeField, Range(0f, 1f)] private float _turnVolume = 0.7f;
        [Tooltip("Winch while the harpoon reels in.")]
        [SerializeField] private AudioSource _reelSource;
        [SerializeField] private SFXType _reelLoop = SFXType.None;
        [SerializeField, Range(0f, 1f)] private float _reelVolume = 0.8f;
        [Tooltip("Loop fade speed, volume per second.")]
        [SerializeField, Min(0.1f)] private float _loopFadeSpeed = 6f;

        private bool _loopsReady;
        private float _turnRate01;

        public void PlayInstalled(Vector3 at) => Play(_installed, at);
        public void PlayDismantled(Vector3 at) => Play(_dismantled, at);
        public void PlayGrab(Vector3 at) => Play(_grab, at);
        public void PlayRelease(Vector3 at) => Play(_release, at);
        public void PlayFire(Vector3 at) => Play(_fire, at);
        public void PlayDryFire(Vector3 at) => Play(_dryFire, at);
        public void PlayImpact(bool flesh, Vector3 at) => Play(flesh ? _impactFlesh : _impactHard, at);
        public void PlayReelStart(Vector3 at) => Play(_reelStart, at);
        public void PlayDocked(Vector3 at) => Play(_docked, at);

        /// <summary>Gun turn rate this frame, 0..1 of full A/D speed.</summary>
        public void SetTurnRate(float rate01) => _turnRate01 = Mathf.Clamp01(rate01);

        public void TickLoops(Component owner, bool reeling)
        {
            if (!_loopsReady) SetupLoops();
            float step = _loopFadeSpeed * Time.deltaTime;
            Fade(_turnSource, _turnRate01 * _turnVolume, step);
            Fade(_reelSource, reeling ? _reelVolume : 0f, step);
        }

        private void SetupLoops()
        {
            // Retried every frame until the audio service is up (it may come after the first LateUpdate).
            if (!ServiceLocator.TryResolve(out IAudioReadService audio)) return;
            _loopsReady = true;
            Configure(_turnSource, _turnLoop, audio);
            Configure(_reelSource, _reelLoop, audio);
        }

        private void Configure(AudioSource source, SFXType type, IAudioReadService audio)
        {
            if (source == null || type == SFXType.None) return;
            source.clip = audio.GetSFX(type);
            source.loop = true;
            source.playOnAwake = false;
            source.spatialBlend = 1f;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.minDistance = _minDistance;
            source.maxDistance = _maxDistance;
            source.volume = 0f;
            if (source.clip != null) source.Play();
        }

        private static void Fade(AudioSource source, float target, float step)
        {
            if (source == null || source.clip == null) return;
            source.volume = Mathf.MoveTowards(source.volume, target, step);
        }

        private void Play(SFXType type, Vector3 at)
        {
            if (type == SFXType.None || !ServiceLocator.TryResolve(out IAudioWriteService audio)) return;
            audio.PlaySFX(type, at, _volume, new SFXRolloff(_minDistance, _maxDistance, AudioRolloffMode.Linear, null));
        }
    }
}
