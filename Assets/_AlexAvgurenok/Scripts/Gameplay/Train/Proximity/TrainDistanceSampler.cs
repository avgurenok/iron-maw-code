using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Player position relative to the consist, split into axes with different gameplay costs.
    /// A straight Euclidean distance mixes them and is therefore misleading.
    /// </summary>
    public readonly struct TrainRelativePosition
    {
        /// <summary>Closest point on the body, for the compass and debugging.</summary>
        public readonly Vector3 ClosestPoint;

        /// <summary>Perpendicular offset from the consist line. Always recoverable (looting range).</summary>
        public readonly float LateralMeters;

        /// <summary>How far the player is ahead of the nose. Self-recovering: the train drives toward them.</summary>
        public readonly float AheadMeters;

        /// <summary>How far the player is behind the tail. The only unrecoverable axis when the train outruns a sprint.</summary>
        public readonly float BehindMeters;

        public TrainRelativePosition(Vector3 closestPoint, float lateral, float ahead, float behind)
        {
            ClosestPoint = closestPoint;
            LateralMeters = lateral;
            AheadMeters = ahead;
            BehindMeters = behind;
        }

        /// <summary>Plain straight distance to the body, for debugging and logs only.</summary>
        public float StraightMeters => Mathf.Sqrt(
            LateralMeters * LateralMeters + Mathf.Max(AheadMeters, BehindMeters) * Mathf.Max(AheadMeters, BehindMeters));
    }

    /// <summary>
    /// "How far is this point from the TRAIN" — as a distance to the whole consist, and split into
    /// axes, because a moving train makes the three directions cost completely different things.
    ///
    /// LATERAL is the exploration budget: always recoverable by running a diagonal intercept.
    /// AHEAD costs nothing at all — the train is driving toward you, wait and it arrives.
    /// BEHIND is the only unrecoverable one when the train outruns a sprint: the gap widens on
    /// its own while you do nothing, so it must not be treated as a tier gradient. Tiers imply
    /// player agency; this axis has none, and gets its own binary alarm instead.
    ///
    /// The anchor is NOT assumed to be at either end: TrainAuthority.CurrentPathOffset sits
    /// wherever the train implementation puts it (nose, coupling, center), so the body span is
    /// described by length + anchor and extends in both directions.
    /// </summary>
    public static class TrainDistanceSampler
    {
        /// <summary>
        /// Fills <paramref name="buffer"/> with path positions from the rear of the consist to the
        /// front. <paramref name="offsetAnchor01"/> = where CurrentPathOffset sits along the body,
        /// measured from the REAR (0 = rear, 0.5 = coupling, 1 = nose).
        /// Call once per tick and reuse for every player — the shape is the same for all of them.
        /// </summary>
        public static int SampleBody(TrainAuthority train, float bodyLengthMeters, float offsetAnchor01, Vector3[] buffer)
        {
            if (train == null || buffer == null || buffer.Length < 2) return 0;

            float anchor = Mathf.Clamp01(offsetAnchor01);
            int count = buffer.Length;
            float step = bodyLengthMeters / (count - 1);

            // A consist without a path (rails not laid yet) stands still; lay the body along its own axis
            // so warmth/proximity don't throw NREs every frame.
            if (train.Path == null)
            {
                Transform t = train.transform;
                Vector3 rear = t.position - t.forward * (bodyLengthMeters * anchor);
                for (int i = 0; i < count; i++) buffer[i] = rear + t.forward * (step * i);
                return count;
            }

            float rearOffset = train.CurrentPathOffset - bodyLengthMeters * anchor;

            for (int i = 0; i < count; i++)
            {
                // Clamp at 0: at session start the rear may not sit on a valid part of the path.
                float offset = Mathf.Max(0f, rearOffset + step * i);
                buffer[i] = train.Path.GetPosition(offset);
            }

            return count;
        }

        /// <summary>
        /// Decomposes a world point against the sampled body. Alongside the consist everything is
        /// lateral; past either end the overshoot is measured along that end's own direction, so
        /// the axes stay meaningful on curves too.
        /// </summary>
        public static TrainRelativePosition Resolve(Vector3[] buffer, int count, Vector3 worldPoint)
        {
            if (buffer == null || count < 2)
                return new TrainRelativePosition(worldPoint, 0f, 0f, 0f);

            FindClosest(buffer, count, worldPoint, out Vector3 closest, out int segment, out float t);

            bool pastRear = segment == 0 && t <= 0.0001f;
            bool pastFront = segment == count - 2 && t >= 0.9999f;

            if (pastRear) return ResolveBeyondEnd(buffer[0], Forward(buffer[0], buffer[1]), worldPoint, isRear: true);
            if (pastFront) return ResolveBeyondEnd(buffer[count - 1], Forward(buffer[count - 2], buffer[count - 1]), worldPoint, isRear: false);

            return new TrainRelativePosition(closest, Vector3.Distance(worldPoint, closest), 0f, 0f);
        }

        /// <summary>
        /// Collapses the three axes into one "effective distance in meters" used by the tier thresholds.
        /// Multipliers express recovery cost, not difficulty: ahead is cheaper, behind is pricier.
        /// Max rather than sum, because a flat-ended corridor reads more clearly than an ellipse.
        /// </summary>
        public static float ToEffectiveDistance(TrainRelativePosition relative, float aheadMultiplier, float behindMultiplier)
        {
            float ahead = relative.AheadMeters / Mathf.Max(0.05f, aheadMultiplier);
            float behind = relative.BehindMeters / Mathf.Max(0.05f, behindMultiplier);

            return Mathf.Max(relative.LateralMeters, Mathf.Max(ahead, behind));
        }

        /// <summary>Closest point on the body polyline — used by the compass.</summary>
        public static Vector3 ClosestPointOnBody(Vector3[] buffer, int count, Vector3 worldPoint)
        {
            if (buffer == null || count < 1) return worldPoint;
            if (count == 1) return buffer[0];

            FindClosest(buffer, count, worldPoint, out Vector3 closest, out _, out _);
            return closest;
        }

        private static TrainRelativePosition ResolveBeyondEnd(Vector3 endPoint, Vector3 forward, Vector3 worldPoint, bool isRear)
        {
            Vector3 toPoint = worldPoint - endPoint;
            float longitudinal = Vector3.Dot(toPoint, forward);
            float lateral = (toPoint - forward * longitudinal).magnitude;

            float ahead = isRear ? 0f : Mathf.Max(0f, longitudinal);
            float behind = isRear ? Mathf.Max(0f, -longitudinal) : 0f;

            return new TrainRelativePosition(endPoint, lateral, ahead, behind);
        }

        private static Vector3 Forward(Vector3 from, Vector3 to)
        {
            Vector3 direction = to - from;
            return direction.sqrMagnitude < 0.0001f ? Vector3.forward : direction.normalized;
        }

        private static void FindClosest(Vector3[] buffer, int count, Vector3 worldPoint,
                                        out Vector3 closest, out int segment, out float t)
        {
            closest = buffer[0];
            segment = 0;
            t = 0f;
            float bestSqr = float.MaxValue;

            for (int i = 1; i < count; i++)
            {
                float localT = ProjectOnSegment(buffer[i - 1], buffer[i], worldPoint);
                Vector3 candidate = Vector3.Lerp(buffer[i - 1], buffer[i], localT);
                float sqr = (candidate - worldPoint).sqrMagnitude;
                if (sqr >= bestSqr) continue;

                bestSqr = sqr;
                closest = candidate;
                segment = i - 1;
                t = localT;
            }
        }

        private static float ProjectOnSegment(Vector3 a, Vector3 b, Vector3 point)
        {
            Vector3 ab = b - a;
            float sqrLength = ab.sqrMagnitude;
            if (sqrLength < 0.0001f) return 0f;

            return Mathf.Clamp01(Vector3.Dot(point - a, ab) / sqrLength);
        }
    }
}
