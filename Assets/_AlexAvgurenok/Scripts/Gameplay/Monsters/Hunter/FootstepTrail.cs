using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Server-only polyline of a player's off-train path — the exact route TrailHunter walks.
    /// Head = newest point, tail trimmed by age, whole thing cleared on return to the train.
    /// </summary>
    public class FootstepTrail
    {
        private const float MinNodeSpacingMeters = 0.05f;

        private readonly List<Vector3> _positions = new();
        private readonly List<float> _timestamps = new();

        /// <summary>How long a node stays walkable by a hunter. Must exceed longest trail / hunter speed.</summary>
        public float HuntableLifetimeSeconds { get; set; } = 240f;

        /// <summary>Cumulative nodes ever dropped from the tail — TrailWalker diffs this itself.</summary>
        public int TotalTrimmedFromTail { get; private set; }

        /// <summary>Bumped on Clear() so walkers self-reset without an explicit call. 🔄</summary>
        public int Generation { get; private set; }

        /// <summary>Live arc length of the whole trail — TrailHuntDirector gates spawning on it.</summary>
        public float TotalLengthMeters { get; private set; }

        public IReadOnlyList<Vector3> Positions => _positions;
        public int NodeCount => _positions.Count;
        public Vector3? HeadPosition => _positions.Count > 0 ? _positions[^1] : null;

        public void RecordStep(Vector3 worldPosition, float timeNow)
        {
            if (_positions.Count > 0 &&
                (worldPosition - _positions[^1]).sqrMagnitude < MinNodeSpacingMeters * MinNodeSpacingMeters)
            {
                // Refresh instead of appending — a standing player must not let the head age out.
                _timestamps[^1] = timeNow;
                return;
            }

            if (_positions.Count > 0)
                TotalLengthMeters += Vector3.Distance(_positions[^1], worldPosition);

            _positions.Add(worldPosition);
            _timestamps.Add(timeNow);
        }

        /// <summary>Drops aged nodes from the tail. Always leaves at least one node as a target.</summary>
        public void TrimAged(float timeNow)
        {
            int removeCount = 0;
            float cutoff = timeNow - HuntableLifetimeSeconds;

            while (removeCount < _positions.Count - 1 && _timestamps[removeCount] < cutoff)
                removeCount++;

            if (removeCount == 0) return;

            for (int i = 0; i < removeCount; i++)
                TotalLengthMeters -= Vector3.Distance(_positions[i], _positions[i + 1]);

            _positions.RemoveRange(0, removeCount);
            _timestamps.RemoveRange(0, removeCount);
            TotalTrimmedFromTail += removeCount;
            TotalLengthMeters = Mathf.Max(0f, TotalLengthMeters);
        }

        /// <summary>World rebase: the ground moved by <paramref name="delta"/>; lengths and timestamps stay.</summary>
        public void Shift(Vector3 delta)
        {
            for (int i = 0; i < _positions.Count; i++) _positions[i] += delta;
        }

        public void Clear()
        {
            _positions.Clear();
            _timestamps.Clear();
            TotalLengthMeters = 0f;
            Generation++;
        }

        /// <summary>Keeps a standing player's head node from ageing out — RecordStep's 0.05 m refresh
        /// branch is unreachable while the recorder gates at 0.3 m. 🧍</summary>
        public void TouchHead(float timeNow)
        {
            if (_timestamps.Count > 0) _timestamps[^1] = timeNow;
        }
    }
}