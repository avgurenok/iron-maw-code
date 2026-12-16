using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Shared "is this sound behind the hull from MY ear" resolver for monster SFX. Every monster
    /// needs the same registry subscription and the same duck+low-pass pair, so it lives here once
    /// instead of being copy-pasted into every voice/footstep script. Duck and cutoff always leave
    /// together: no call site can apply one and forget the other.
    /// </summary>
    [Serializable]
    public class MonsterAudioOcclusion
    {
        [Tooltip("Volume multiplier when the source is behind the train hull.")]
        [SerializeField, Range(0f, 1f)] private float _occludedVolumeMultiplier = 0.4f;
        [Tooltip("Low-pass cutoff when occluded. Lower = more muffled, more clearly 'behind a wall'.")]
        [SerializeField] private float _occludedLowPassCutoffHz = 1100f;

        private VoiceProximityController _proximity;
        private IDisposable _subscription;

        /// <summary>Call from OnNetworkSpawn/OnEnable. Idempotent; a second call is a no-op.</summary>
        public void Bind()
        {
            if (_subscription != null) return;

            IRuntimeRegistry registry = ServiceLocator.Resolve<IRuntimeRegistry>();
            _subscription = registry.Slot<VoiceProximityController>().Bind(proximity => { _proximity = proximity; return () => _proximity = null; });
        }

        public void Unbind()
        {
            _subscription?.Dispose();
            _subscription = null;
            _proximity = null;
        }

        /// <summary>Volume to play at + a ready falloff for that same call.</summary>
        public (float volume, SFXRolloff rolloff) Resolve(Vector3 sourcePosition, float baseVolume,
            float minDistance, float maxDistance, float pitch = 1f)
        {
            bool occluded = IsOccluded(sourcePosition);

            float volume = occluded ? baseVolume * _occludedVolumeMultiplier : baseVolume;
            float? cutoffHz = occluded ? _occludedLowPassCutoffHz : null;

            return (volume, new SFXRolloff(minDistance, maxDistance, AudioRolloffMode.Linear, cutoffHz, pitch: pitch));
        }

        /// <summary>Same, with the reach taken from an AudioTuning tune (volume is passed separately: it may carry variance).</summary>
        public (float volume, SFXRolloff rolloff) Resolve(Vector3 sourcePosition, float baseVolume, in SfxTune tune, float pitch = 1f)
        {
            SFXRolloff reach = tune.Rolloff();
            return Resolve(sourcePosition, baseVolume, reach.MinDistance, reach.MaxDistance, pitch);
        }

        private bool IsOccluded(Vector3 sourcePosition)
        {
            if (_proximity == null) return false;
            if (!_proximity.TryGetSpatialState(sourcePosition, out var state)) return false;

            return state.IsOccluded;
        }
    }
}