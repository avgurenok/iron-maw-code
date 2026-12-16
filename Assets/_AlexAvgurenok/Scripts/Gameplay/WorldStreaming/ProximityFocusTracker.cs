using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The list of points around which physics, particles and colliders must stay real:
    ///
    ///  - ALL players known to this machine, not just the local one. The server reads triggers,
    ///    so culling by the host's own player would drop a teammate through missing ground.
    ///    Sourced from PlayerComponentsContainer, which every player registers (unlike the
    ///    owner-gated PlayerController/InteractionPredictor).
    ///  - External points from systems that need physics away from players (train cars,
    ///    Trail Hunter).
    ///
    /// The tracker only knows points; consumers (WorldItemActivationDirector)
    /// decide what to enable with their own radii.
    /// </summary>
    public sealed class ProximityFocusTracker : IDisposable
    {
        private readonly List<Transform> _points = new();
        private readonly IDisposable _playerSubscription;

        /// <summary>Bumped whenever the set of points changes; consumers reset their caches on it.</summary>
        public int Version { get; private set; }

        public int Count => _points.Count;
        public Transform this[int index] => _points[index];

        public ProximityFocusTracker(IRuntimeRegistry registry)
        {
            _playerSubscription = registry.Subscribe<PlayerComponentsContainer>(
                onAdd: player => Add(player != null ? player.transform : null),
                onRemove: player => Remove(player != null ? player.transform : null));
        }

        public void Dispose()
        {
            _playerSubscription?.Dispose();
            _points.Clear();
            Version++;
        }

        /// <summary>
        /// Adds a non-player point (idempotent). The caller MUST remove it on OnDestroy/OnNetworkDespawn,
        /// or a chunk of the world stays enabled around a dead object forever.
        /// </summary>
        public void Add(Transform point)
        {
            if (point == null || _points.Contains(point)) return;
            _points.Add(point);
            Version++;
        }

        public void Remove(Transform point)
        {
            if (point == null || !_points.Remove(point)) return;
            Version++;
        }

        /// <summary>True if any point is within radius (squared distances, no sqrt).</summary>
        public bool IsWithin(Vector3 position, float radius)
        {
            float sqrRadius = radius * radius;

            for (int i = 0; i < _points.Count; i++)
            {
                Transform point = _points[i];
                if (point == null) continue;
                if ((position - point.position).sqrMagnitude <= sqrRadius) return true;
            }

            return false;
        }

        /// <summary>Squared distance to the nearest point (PositiveInfinity when there is none).</summary>
        public float NearestSqrDistance(Vector3 position)
        {
            float best = float.PositiveInfinity;
            for (int i = 0; i < _points.Count; i++)
            {
                Transform point = _points[i];
                if (point == null) continue;
                best = Mathf.Min(best, (position - point.position).sqrMagnitude);
            }
            return best;
        }

        /// <summary>
        /// Per-consumer movement watch. Not shared: with one baseline, the first consumer would
        /// consume the change and the second would think nothing moved.
        /// </summary>
        public sealed class MovementWatch
        {
            private readonly List<Vector3> _lastPositions = new();
            private int _lastVersion = -1;

            /// <summary>
            /// True if the last NeedsRecompute fired because the set of points changed (a spawn or
            /// respawn, a new car), not plain movement. A new point may have NOTHING around it yet,
            /// so consumers must not enable the world there on the normal per-frame budget.
            /// </summary>
            public bool LastChangeWasStructural { get; private set; }

            /// <summary>
            /// True if the set changed or any point moved more than threshold. Side effect: stores
            /// current positions as the new baseline, so call exactly once per frame.
            /// </summary>
            public bool NeedsRecompute(ProximityFocusTracker tracker, float threshold)
            {
                LastChangeWasStructural = false;
                if (tracker == null || tracker.Count == 0) return false;

                bool changed = _lastVersion != tracker.Version;
                if (changed)
                {
                    LastChangeWasStructural = true;
                    _lastVersion = tracker.Version;
                    _lastPositions.Clear();
                    for (int i = 0; i < tracker.Count; i++)
                        _lastPositions.Add(tracker[i] != null ? tracker[i].position : Vector3.zero);
                    return true;
                }

                float sqrThreshold = threshold * threshold;
                for (int i = 0; i < tracker.Count; i++)
                {
                    Transform point = tracker[i];
                    if (point == null) continue;
                    if ((point.position - _lastPositions[i]).sqrMagnitude <= sqrThreshold) continue;

                    changed = true;
                    break;
                }

                if (!changed) return false;

                for (int i = 0; i < tracker.Count; i++)
                    _lastPositions[i] = tracker[i] != null ? tracker[i].position : Vector3.zero;

                return true;
            }
        }
    }
}
