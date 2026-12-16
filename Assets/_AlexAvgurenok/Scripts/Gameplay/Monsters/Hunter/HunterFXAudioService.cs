using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Client-local dread layer for the hunter: one continuous hum whose volume and pitch track
    /// the distance from THIS client's ear to the nearest hunter. Never networked — every client
    /// computes its own, exactly as VoidDreadDirector does for the black hole.
    ///
    /// Runs on SFXBus.Monster, so the hum survives whatever ducks the world bus far from the train.
    /// Single hum for ALL hunters by design: the pool is keyed by SFXType, so two concurrent
    /// hunters cannot own two HunterHum0 loops. Nearest wins.
    /// </summary>
    [DefaultExecutionOrder(200)]
    public class HunterFXAudioService : MonoBehaviour, IRuntimable
    {
        // Hum type, distances, curve, pitch, lunge drop-out and fade: AudioTuning -> Hunter.hum*.

        private readonly List<TrailHunter> _hunters = new();
        private readonly Lazy<IAudioWriteService> _audio = new(() => ServiceLocator.Resolve<IAudioWriteService>());

        // Throttle for the scene-scan fallback when no listener is cached or registered. See TryResolveListener.
        private const float ListenerRescanInterval = 1f;

        private IRuntimeRegistry _runtimeRegistry;
        private IDisposable _hunterSubscription;
        private AudioListener _listener;
        private float _nextListenerScanTime;
        private static AudioTuningSO.HunterSection Fx => AudioTuningSO.Instance.Hunter;
        private AudioSource _humSource;
        private float _lungeBlend;

        private bool _hasWarnedMissingHum;

        private void Awake()
        {
            _runtimeRegistry = ServiceLocator.Resolve<IRuntimeRegistry>();
            _runtimeRegistry.Register(this);
        }

        private void OnEnable()
        {
            _hunterSubscription = _runtimeRegistry.Subscribe<TrailHunter>(
                onAdd: hunter => { if (!_hunters.Contains(hunter)) _hunters.Add(hunter); },
                onRemove: hunter => _hunters.Remove(hunter));
        }

        private void OnDisable()
        {
            _hunterSubscription?.Dispose();
            _hunterSubscription = null;
            StopHum();
        }

        private void OnDestroy() => _runtimeRegistry?.Unregister(this);

        private void Update()
        {
            if (!TryResolveListener()) return;

            TrailHunter nearest = FindNearest(_listener.transform.position, out float distance);
            if (nearest == null || distance > Fx.humStartDistance)
            {
                StopHum();
                return;
            }

            DriveHum(nearest, distance);
        }

        /// <summary>
        /// The ear, not the camera — that's what 3D falloff is actually measured from. Comes from the registry
        /// (PlayerCameraController registers only for the local owner). The scene scan is a throttled fallback,
        /// since a listener is often absent for long stretches (loading, briefing) and an unthrottled scan
        /// of a ~30k-object scene every frame was a real cost.
        /// </summary>
        private bool TryResolveListener()
        {
            if (_listener != null && _listener.isActiveAndEnabled) return true;

            if (_runtimeRegistry != null && _runtimeRegistry.TryGetFirst(out PlayerCameraController localCamera)
                && localCamera != null && localCamera.AudioListener != null
                && localCamera.AudioListener.isActiveAndEnabled)
            {
                _listener = localCamera.AudioListener;
                return true;
            }

            if (Time.unscaledTime < _nextListenerScanTime) return false;
            _nextListenerScanTime = Time.unscaledTime + ListenerRescanInterval;

            _listener = FindAnyObjectByType<AudioListener>();
            return _listener != null;
        }

        private TrailHunter FindNearest(Vector3 earPosition, out float distance)
        {
            TrailHunter nearest = null;
            float nearestSqr = float.MaxValue;

            for (int i = _hunters.Count - 1; i >= 0; i--)
            {
                TrailHunter hunter = _hunters[i];
                if (hunter == null) { _hunters.RemoveAt(i); continue; }

                float sqr = (hunter.transform.position - earPosition).sqrMagnitude;
                if (sqr >= nearestSqr) continue;
                nearestSqr = sqr;
                nearest = hunter;
            }

            distance = nearest != null ? Mathf.Sqrt(nearestSqr) : float.MaxValue;
            return nearest;
        }

        private void DriveHum(TrailHunter hunter, float distance)
        {
            if (_humSource == null) StartHum(hunter.transform.position);
            if (_humSource == null) return;

            float proximity = Fx.humVolumeCurve.Evaluate(
                Mathf.Clamp01(Mathf.InverseLerp(Fx.humStartDistance, Fx.humFullDistance, distance)));

            float lungeTarget = hunter.IsLunging ? 1f : 0f;
            _lungeBlend = Mathf.MoveTowards(_lungeBlend, lungeTarget, Fx.humLungeBlendSpeed * Time.deltaTime);

            _humSource.transform.position = hunter.transform.position;
            _humSource.volume = proximity * Fx.humMaxVolume * Mathf.Lerp(1f, Fx.humLungeMultiplier, _lungeBlend);
            _humSource.pitch = Mathf.Lerp(Fx.humPitch.x, Fx.humPitch.y, proximity);
        }

        private void StartHum(Vector3 position)
        {
            _lungeBlend = 0f;
            var rolloff = new SFXRolloff(Fx.humStartDistance, Fx.humStartDistance * 2f, Fx.humRolloff);
            _humSource = _audio.Value.PlaySFXLoop(Fx.humSfx, SFXBus.Monster, position, 0f, rolloff);

            if (_humSource != null || _hasWarnedMissingHum) return;

            _hasWarnedMissingHum = true;
            Debug.LogError($"[{nameof(HunterFXAudioService)}] PlaySFXLoop({Fx.humSfx}) returned null; " +
                           $"no clip assigned in AudioManager.", this);
        }

        private void StopHum()
        {
            if (_humSource == null) return;
            _humSource = null;
            _lungeBlend = 0f;
            _audio.Value.FadeOutSFXLoop(Fx.humSfx, SFXBus.Monster, Fx.humFadeOutSeconds);
        }
    }
}