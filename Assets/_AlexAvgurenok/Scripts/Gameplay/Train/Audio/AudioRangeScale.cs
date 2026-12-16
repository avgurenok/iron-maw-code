using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Remembers one AudioSource's authored min/max distance and rescales both by a live multiplier
    /// (1 = as authored, 0.5 = half the reach, 2 = double). Scaling both keeps the rolloff shape, so
    /// Linear and Custom curves simply contract. Scale 0 cannot be expressed as a distance: the caller mutes.
    /// A class, not a struct: it is stored in arrays and mutated in place.
    /// </summary>
    public sealed class AudioRangeScale
    {
        private const float MinReach = 0.05f;

        private readonly AudioSource _source;
        private readonly float _min;
        private readonly float _max;
        private float _applied = -1f;

        public AudioRangeScale(AudioSource source)
        {
            _source = source;
            if (source == null) return;
            _min = source.minDistance;
            _max = source.maxDistance;
        }

        /// <summary>Cheap when unchanged: writes the source only when the scale moved.</summary>
        public void Apply(float scale)
        {
            if (_source == null || Mathf.Approximately(scale, _applied)) return;
            _applied = scale;

            float s = Mathf.Max(scale, 0f);
            float min = Mathf.Max(MinReach, _min * s);
            _source.minDistance = min;
            _source.maxDistance = Mathf.Max(min + MinReach, _max * s);
        }
    }
}
