using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Walks a FootstepTrail at a fixed speed, chasing its head. No physics, no pathfinding:
    /// the trail already encodes every jump the player made, so following it reproduces them.
    /// Same arc-length + segment-search math as TrainPath, but on a buffer that grows and trims.
    /// </summary>
    public class TrailWalker
    {
        /// <summary>Everything the walker needs to move. Filled by TrailHunter from its inspector.</summary>
        public struct Settings
        {
            public float FollowSpeed;
            public float LungeSpeed;
            public float LungeEnterDistance;
            /// <summary>Seconds within which the lunge must reach; if its own speed is too slow, it accelerates.</summary>
            public float MaxLungeSeconds;
            public float CatchDistance;
            public float StopDistance;
            public float GroundOffset;
            public float VerticalReach;
            public LayerMask GroundMask;
            public LayerMask LungeBlockingMask;
        }

        private const float RejoinDistance = 0.5f;
        private const float LineOfSightHeight = 1.2f;

        private readonly FootstepTrail _trail;
        private readonly Settings _settings;

        private readonly List<float> _cumulativeLength = new();
        private float _distanceAlongTrail;
        private int _trackedNodeCount;
        private int _lastSeenTrimTotal;
        private int _lastSeenGeneration;

        public bool HasPath => _trail.NodeCount >= 2;
        public Vector3 CurrentPosition { get; private set; }
        public bool HasCaughtPlayer { get; private set; }

        /// <summary>True while beelining at the player instead of following the polyline.</summary>
        public bool IsLunging { get; private set; }
        private float _lungeElapsed;

        /// <summary>Trail speed multiplier (surges/pauses x long-hunt ramp). Set by TrailHunter.</summary>
        public float FollowSpeedMultiplier { get; set; } = 1f;

        /// <summary>Lunge speed multiplier (long-hunt ramp, so the lunge is never slower than the walk).</summary>
        public float LungeSpeedMultiplier { get; set; } = 1f;

        public TrailWalker(FootstepTrail trail, Settings settings)
        {
            _trail = trail;
            _settings = settings;
            _settings.StopDistance = Mathf.Min(settings.StopDistance, settings.CatchDistance * 0.9f);
            _lastSeenTrimTotal = trail.TotalTrimmedFromTail;
            _lastSeenGeneration = trail.Generation;
        }

        /// <summary>
        /// Drops the walker onto the trail at least N meters (arc length) back from the head AND at least
        /// <paramref name="minPlanarClearance"/> meters from the live player in a straight line. Arc length alone is not
        /// enough: a player circling while looting packs 90 m of trail into a few meters, which spawned the hunter inside
        /// lunge range (instant, inevitable strike). Searches further back toward the tail; false if no point qualifies.
        /// </summary>
        public bool PlaceBehindHead(float metersBehindHead, Vector3 livePlayerPosition, float minPlanarClearance)
        {
            SyncWithTrail();
            if (!HasPath) return false;

            float sqrClearance = minPlanarClearance * minPlanarClearance;
            float start = _cumulativeLength[^1] - metersBehindHead;
            if (start < 0f) return false;

            // Exact spawn point first, then every node further back (nodes are ~0.3 m apart).
            float found = -1f;
            if (PlanarSqrDistance(SampleAt(start), livePlayerPosition) >= sqrClearance) found = start;
            else
            {
                for (int i = FindSegmentIndex(start); i >= 0; i--)
                {
                    if (PlanarSqrDistance(_trail.Positions[i], livePlayerPosition) < sqrClearance) continue;
                    found = _cumulativeLength[i];
                    break;
                }
            }
            if (found < 0f) return false;

            _distanceAlongTrail = found;
            CurrentPosition = SnapToGround(SampleAt(_distanceAlongTrail));
            return true;
        }

        public void Tick(float deltaTime, Vector3 livePlayerPosition)
        {
            SyncWithTrail();

            if (!HasPath)
            {
                StopLunge();
                return;
            }

            if (ShouldLunge(livePlayerPosition))
            {
                if (!IsLunging) _lungeElapsed = 0f;
                IsLunging = true;
                AdvanceLunge(deltaTime, livePlayerPosition);
                return;
            }

            // Player broke away mid-lunge: re-anchor to where the hunter physically is, or the
            // next follow step would sample the stale pre-lunge offset and snap back visibly.
            if (IsLunging)
            {
                _distanceAlongTrail = FindNearestOffset(CurrentPosition);
                StopLunge();
            }

            AdvanceAlongTrail(deltaTime);
        }

        /// <summary>
        /// Pure proximity + line of sight, measured on the horizontal plane. Deliberately NOT gated
        /// on reaching the trail head: a player looping back over their own path stands next to the
        /// hunter while meters of polyline still lie ahead of it.
        /// </summary>
        private bool ShouldLunge(Vector3 livePlayerPosition)
        {
            // A started lunge is inevitable: distance, height and walls no longer interrupt it.
            if (IsLunging) return true;

            float threshold = _settings.LungeEnterDistance;
            if (PlanarSqrDistance(livePlayerPosition, CurrentPosition) > threshold * threshold) return false;
            if (Mathf.Abs(livePlayerPosition.y - CurrentPosition.y) > _settings.VerticalReach) return false;

            return HasLineOfSight(livePlayerPosition);
        }

        private bool HasLineOfSight(Vector3 livePlayerPosition)
        {
            if (_settings.LungeBlockingMask.value == 0) return true;

            Vector3 from = CurrentPosition + Vector3.up * LineOfSightHeight;
            Vector3 to = livePlayerPosition + Vector3.up * LineOfSightHeight;
            return !Physics.Linecast(from, to, _settings.LungeBlockingMask, QueryTriggerInteraction.Ignore);
        }

        private void StopLunge()
        {
            IsLunging = false;
            HasCaughtPlayer = false;
        }

        private void AdvanceAlongTrail(float deltaTime)
        {
            HasCaughtPlayer = false;

            Vector3 onTrail = SnapToGround(SampleAt(_distanceAlongTrail));

            // Off the polyline after a broken lunge: walk back onto it instead of teleporting.
            if ((onTrail - CurrentPosition).sqrMagnitude > RejoinDistance * RejoinDistance)
            {
                CurrentPosition = Vector3.MoveTowards(CurrentPosition, onTrail, _settings.FollowSpeed * FollowSpeedMultiplier * deltaTime);
                return;
            }

            float available = _cumulativeLength[^1] - _distanceAlongTrail;
            _distanceAlongTrail += Mathf.Min(_settings.FollowSpeed * FollowSpeedMultiplier * deltaTime, available);
            CurrentPosition = SnapToGround(SampleAt(_distanceAlongTrail));
        }

        /// <summary>
        /// Planar, not 3D: SnapToGround pins the hunter to the floor, so a player standing 1.5 m up
        /// on a rock is at arm's length horizontally while a 3D check could never close the gap
        /// (the hunter would stand under the player doing nothing).
        /// </summary>
        private void AdvanceLunge(float deltaTime, Vector3 livePlayerPosition)
        {
            Vector3 toPlayer = livePlayerPosition - CurrentPosition;
            Vector3 planar = new(toPlayer.x, 0f, toPlayer.z);
            float planarDistance = planar.magnitude;

            // Height doesn't save you during the lunge: it reaches you on a rock too.
            HasCaughtPlayer = planarDistance <= _settings.CatchDistance;

            // Speeds up if its own speed can't make the deadline; the lunge can't be outrun.
            _lungeElapsed += deltaTime;
            float timeLeft = Mathf.Max(_settings.MaxLungeSeconds - _lungeElapsed, deltaTime);
            float speed = Mathf.Max(_settings.LungeSpeed * LungeSpeedMultiplier,
                (planarDistance - _settings.StopDistance) / timeLeft);

            float step = Mathf.Min(speed * deltaTime,
                Mathf.Max(0f, planarDistance - _settings.StopDistance));

            if (step <= 0.0001f || planarDistance < 0.0001f) return;
            CurrentPosition = SnapToGround(CurrentPosition + planar / planarDistance * step);
        }

        private static float PlanarSqrDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return dx * dx + dz * dz;
        }

        /// <summary>
        /// Self-heals against trim and Clear() by diffing the trail's own counters: no caller
        /// has to pass trim counts or remember to reset us, so frame order can't corrupt state.
        /// </summary>
        private void SyncWithTrail()
        {
            if (_lastSeenGeneration != _trail.Generation)
            {
                _cumulativeLength.Clear();
                _distanceAlongTrail = 0f;
                _trackedNodeCount = 0;
                IsLunging = false;
                _lastSeenGeneration = _trail.Generation;
                _lastSeenTrimTotal = _trail.TotalTrimmedFromTail;
            }

            int trimmed = _trail.TotalTrimmedFromTail - _lastSeenTrimTotal;
            _lastSeenTrimTotal = _trail.TotalTrimmedFromTail;
            if (trimmed > 0) ShiftForTrimmedNodes(trimmed);

            AppendNewNodes();
        }

        /// <summary>
        /// Re-baselines the cache so it stays index-aligned with the trail instead of being
        /// wiped; a wholesale clear breaks on frames that trim AND append at once.
        /// </summary>
        private void ShiftForTrimmedNodes(int trimmedCount)
        {
            if (_cumulativeLength.Count == 0)
            {
                _trackedNodeCount = Mathf.Max(0, _trackedNodeCount - trimmedCount);
                return;
            }

            int clamped = Mathf.Min(trimmedCount, _cumulativeLength.Count - 1);
            float removedLength = _cumulativeLength[clamped];

            _cumulativeLength.RemoveRange(0, clamped);
            for (int i = 0; i < _cumulativeLength.Count; i++)
                _cumulativeLength[i] -= removedLength;

            _distanceAlongTrail = Mathf.Max(0f, _distanceAlongTrail - removedLength);
            _trackedNodeCount -= clamped;
        }

        private void AppendNewNodes()
        {
            IReadOnlyList<Vector3> positions = _trail.Positions;

            if (_cumulativeLength.Count == 0 && positions.Count > 0)
            {
                _cumulativeLength.Add(0f);
                _trackedNodeCount = 1;
            }

            for (int i = _trackedNodeCount; i < positions.Count; i++)
                _cumulativeLength.Add(_cumulativeLength[^1] + Vector3.Distance(positions[i - 1], positions[i]));

            _trackedNodeCount = positions.Count;
        }

        private Vector3 SampleAt(float distance)
        {
            IReadOnlyList<Vector3> positions = _trail.Positions;
            int segment = FindSegmentIndex(distance);

            float segStart = _cumulativeLength[segment];
            float segLength = Mathf.Max(_cumulativeLength[segment + 1] - segStart, 0.0001f);

            return Vector3.Lerp(positions[segment], positions[segment + 1],
                Mathf.Clamp01((distance - segStart) / segLength));
        }

        private int FindSegmentIndex(float distance)
        {
            int lo = 0, hi = _cumulativeLength.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (_cumulativeLength[mid] <= distance) lo = mid;
                else hi = mid - 1;
            }
            return Mathf.Clamp(lo, 0, _trail.Positions.Count - 2);
        }

        /// <summary>Reverse of SampleAt: coarse node scan then segment projection, as TrainPath does.</summary>
        private float FindNearestOffset(Vector3 worldPosition)
        {
            IReadOnlyList<Vector3> positions = _trail.Positions;

            int nearestIndex = 0;
            float nearestSqr = float.MaxValue;

            for (int i = 0; i < positions.Count; i++)
            {
                float sqr = (positions[i] - worldPosition).sqrMagnitude;
                if (sqr >= nearestSqr) continue;
                nearestSqr = sqr;
                nearestIndex = i;
            }

            float bestOffset = _cumulativeLength[nearestIndex];
            TryRefineSegment(nearestIndex - 1, worldPosition, ref bestOffset, ref nearestSqr);
            TryRefineSegment(nearestIndex, worldPosition, ref bestOffset, ref nearestSqr);

            return bestOffset;
        }

        private void TryRefineSegment(int segmentIndex, Vector3 worldPosition, ref float bestOffset, ref float bestSqr)
        {
            IReadOnlyList<Vector3> positions = _trail.Positions;
            if (segmentIndex < 0 || segmentIndex >= positions.Count - 1) return;

            Vector3 a = positions[segmentIndex];
            Vector3 ab = positions[segmentIndex + 1] - a;
            float abSqr = ab.sqrMagnitude;
            if (abSqr < 0.0001f) return;

            float t = Mathf.Clamp01(Vector3.Dot(worldPosition - a, ab) / abSqr);
            float sqr = (a + ab * t - worldPosition).sqrMagnitude;
            if (sqr >= bestSqr) return;

            bestSqr = sqr;
            bestOffset = Mathf.Lerp(_cumulativeLength[segmentIndex], _cumulativeLength[segmentIndex + 1], t);
        }

        /// <summary>
        /// Raycasts to the real surface before applying the offset: a naive lerp of two node
        /// heights can sit under or above the ground on slopes, making the hunter sink or float.
        /// </summary>
        private Vector3 SnapToGround(Vector3 interpolated)
        {
            const float StartHeight = 5f;
            const float MaxDistance = 20f;

            Vector3 origin = interpolated + Vector3.up * StartHeight;
            // Ignore triggers: the player's DreadVolume on Default made the hunter stand on their head.
            if (Physics.Raycast(origin, Vector3.down, out RaycastHit hit, MaxDistance, _settings.GroundMask, QueryTriggerInteraction.Ignore))
                return hit.point + Vector3.up * _settings.GroundOffset;

            return interpolated + Vector3.up * _settings.GroundOffset; // gap in the trail: keep lerped height
        }
    }
}