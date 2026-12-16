using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEngine;
using WSMGameStudio.Splines;

namespace Avgurenok.Gameplay
{
    public enum TrainPathSource : byte
    {
        /// <summary>Railroad Builder splines: RailroadGenerator tiles or the manual _splines list.</summary>
        Splines,
        /// <summary>Fallback: reconstruct the axis from rail mesh colliders (legacy path).</summary>
        MeshColliders,
    }

    /// <summary>
    /// Primary source (TrainPathSource.Splines): the ordered WSM Railroad Builder splines —
    /// either the generated tiles of RailroadGenerator or a hand-authored _splines list. The
    /// spline IS the track axis, so no extraction/stitching/smoothing guesswork is needed.
    ///
    /// Fallback source (TrainPathSource.MeshColliders):
    /// builds the train's path automatically from the railroad asset's mesh colliders.
    /// Feed it the (unordered, arbitrarily oriented) collider pieces — it extracts each
    /// piece's centerline, stitches pieces into one ordered polyline, then resamples it
    /// through Catmull-Rom for a smooth ride over hilly terrain (no manual waypoints).
    /// Public API (GetPosition/GetRotation by offset) is unchanged for TrainAuthority.
    ///
    /// Execution order is deliberately earlier than every consumer (TrainAuthority=-600,
    /// TrainBogie=-50, TrainCoupling=-30) so _points is guaranteed built in THIS Awake()
    /// before any of theirs run — GetOffsetAtPosition/GetPosition are safe to call from
    /// any other class's Awake(), not just Start().
    /// </summary>
    [DefaultExecutionOrder(-700)]
    public class TrainPath : MonoBehaviour, IRuntimable
    {
        [Header("Source")]
        [SerializeField] private TrainPathSource _source = TrainPathSource.Splines;
        [Tooltip("Splines: the procedural railroad. If set, its tiles are used in order and _splines is ignored.")]
        [SerializeField, OptionalValue] private RailroadGenerator _railroad;
        [Tooltip("Splines without a generator: Railroad Builder splines strictly in travel order.")]
        [SerializeField, OptionalValue] private Spline[] _splines;
        [Tooltip("Spline sampling step, meters, before Catmull-Rom smoothing.")]
        [SerializeField, Min(0.25f)] private float _splineSampleStep = 2f;

        [Header("Fallback: Mesh Colliders")]
        [Tooltip("All rail piece mesh colliders (deck + vertical), any order, any orientation. Only used with Source = MeshColliders.")]
        [SerializeField, OptionalValue] private MeshCollider[] _railColliders;

        [Header("Route Length")]
        [Tooltip(
            "Meters to hold the train BACK from the route's true geometric end. The full rail " +
            "geometry is still extracted and kept intact (bogies/couplings always have real track " +
            "under them, no extrapolation past a fake cut) — only StopOffset is pulled inward by " +
            "this amount, telling TrainAuthority where to stop. 0 disables this and the train " +
            "runs the full route.")]
        [SerializeField, Min(0f)] private float _endHoldbackMeters = 0f;
        [Tooltip(
            "The locomotive itself, manually placed on the rails somewhere in the scene — almost " +
            "never at the route's geometric start (offset 0). RouteDistanceMeters is measured FROM " +
            "this point, not from raw offset 0, so the briefing prints the distance this train will " +
            "actually travel this session. Only transform.position is read (once, at Awake), so this " +
            "is safe regardless of TrainAuthority's own Awake/OnNetworkSpawn timing — see " +
            "BakeRouteDistance. Leave unassigned to fall back to the old (StopOffset-from-zero) value.")]
        [SerializeField, OptionalValue] private TrainAuthority _train;

        [Header("Resampling")]
        [Tooltip("Distance in meters between resampled points along the smoothed spline.")]
        [SerializeField] private float _resampleStep = 2f;
        [Tooltip("How far ahead/behind (in resampled points) to average for the up-vector, smoothing out sudden slope changes.")]
        [SerializeField] private int _upVectorSmoothingWindow = 3;
        [Tooltip(
            "Moving-average window applied to extracted control points BEFORE Catmull-Rom, in neighbors-per-side. " +
            "Kills single noisy centroids from mesh extraction without flattening real hills (hills span many points). " +
            "0 disables smoothing. Raise only if you still see tiny dips/bumps near path junctions after tuning this.")]
        [SerializeField] private int _controlPointSmoothingWindow = 2;

        private readonly Lazy<IRuntimeRegistry> _runtimeRegistry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private Vector3[] _points;
        private double[] _cumulativeLength; // double: 2 mm float ULP at 16-32 km (floating origin 3d)
        private double _totalLength;
        private double _stopOffset;
        private float _routeDistanceMeters;
        private bool _isAtPathEnd;

        private void Awake()
        {
            BuildPath();
            if (_source == TrainPathSource.Splines && _railroad != null)
                _railroad.TrackExtended += AppendSplines;
            WorldOrigin.Subscribe(this, ShiftPoints);
        }

        /// <summary>World rebase: the baked polyline is world space. Lengths and every path offset stay valid.</summary>
        private void ShiftPoints(Vector3 delta)
        {
            if (_points == null) return;
            for (int i = 0; i < _points.Length; i++) _points[i] += delta;
        }

        private void OnDestroy()
        {
            if (_railroad != null) _railroad.TrackExtended -= AppendSplines;
        }

        /// <summary>
        /// Rebuilds the path from the generator's current splines after ProceduralWorldDirector.Rebuild (in-place
        /// restart). All offsets restart from zero, so consumers (train, bogies, monster) must be created AFTER this call.
        /// </summary>
        public void Rebuild()
        {
            if (_railroad != null) _railroad.TrackExtended -= AppendSplines;

            _points = null;
            _cumulativeLength = null;
            _totalLength = 0f;
            _stopOffset = 0f;
            _routeDistanceMeters = 0f;
            _isAtPathEnd = false;

            BuildPath();
            if (_source == TrainPathSource.Splines && _railroad != null)
                _railroad.TrackExtended += AppendSplines;
        }

        /// <summary>The path grew (a world link was built ahead). Fires on every machine.</summary>
        public event Action Extended;

        /// <summary>World generator whose splines built the path (null for a manual list or mesh colliders).</summary>
        public RailroadGenerator Railroad => _source == TrainPathSource.Splines ? _railroad : null;

        // Registered so non-gameplay systems (loading briefing, map/HUD) can read route metrics without a scene search.
        // OnEnable runs after Awake, so _stopOffset is already baked.
        private void OnEnable() => _runtimeRegistry.Value.Register(this);
        private void OnDisable() => _runtimeRegistry.Value.Unregister(this);

        private void BuildPath()
        {
            bool fromSplines = _source == TrainPathSource.Splines;
            List<Vector3> centerline = fromSplines ? SampleSplines() : ExtractAndStitchCenterline();
            if (centerline.Count < 2)
            {
                Debug.LogError($"[TrainPath] '{name}': centerline from {_source} failed, got {centerline.Count} points.", this);
                return;
            }

            // A spline is the exact track axis with no noise: smoothing would only eat curve radius.
            List<Vector3> smoothed = fromSplines ? centerline : SmoothControlPoints(centerline, _controlPointSmoothingWindow);
            List<Vector3> resampled = CatmullRomResample(smoothed, _resampleStep);
            _points = resampled.ToArray();
            BakeCumulativeLength();
            BakeStopOffset();
            BakeRouteDistance();
        }

        /// <summary>
        /// Concatenates the ordered splines into one polyline, sampled at ~_splineSampleStep.
        /// Each spline's first point is skipped after the first one (tiles share their joint).
        /// A spline whose start is closer to the PREVIOUS spline's start than its end is walked
        /// backwards — hand-authored lists don't have to agree on direction.
        /// </summary>
        private List<Vector3> SampleSplines()
        {
            IReadOnlyList<Spline> splines = _railroad != null ? _railroad.OrderedSplines : _splines;
            var points = new List<Vector3>();
            if (splines == null) return points;

            SampleSplinesInto(splines, points);
            return points;
        }

        private void SampleSplinesInto(IReadOnlyList<Spline> splines, List<Vector3> points)
        {
            foreach (Spline spline in splines)
            {
                if (spline == null || spline.CurveCount == 0) continue;

                int steps = Mathf.Max(2, Mathf.CeilToInt(ApproximateLength(spline) / _splineSampleStep));
                bool reverse = points.Count > 0
                    && (spline.GetPoint(1f) - points[^1]).sqrMagnitude < (spline.GetPoint(0f) - points[^1]).sqrMagnitude;

                for (int i = points.Count > 0 ? 1 : 0; i <= steps; i++)
                {
                    float t = (float)i / steps;
                    points.Add(spline.GetPoint(reverse ? 1f - t : t));
                }
            }
        }

        /// <summary>
        /// The world is endless: RailroadGenerator built a new link, so the path is extended at the end.
        /// Offsets already traveled don't change (offset 0 is still the session start), so TrainAuthority, bogies and
        /// the void recompute nothing. The path isn't trimmed behind: bare points every 2 m (~1 MB per 100 km).
        /// </summary>
        private void AppendSplines(IReadOnlyList<Spline> splines)
        {
            if (_points == null || _points.Length < 2 || splines == null || splines.Count == 0) return;

            var control = new List<Vector3> { _points[^1] };
            SampleSplinesInto(splines, control);
            if (control.Count < 2) return;

            List<Vector3> resampled = CatmullRomResample(control, _resampleStep);
            int added = resampled.Count - 1; // [0] is the existing last point.
            if (added <= 0) return;

            int oldCount = _points.Length;
            Array.Resize(ref _points, oldCount + added);
            Array.Resize(ref _cumulativeLength, oldCount + added);
            for (int i = 1; i <= added; i++)
            {
                int index = oldCount - 1 + i;
                _points[index] = resampled[i];
                _cumulativeLength[index] = _cumulativeLength[index - 1] + Vector3.Distance(_points[index - 1], _points[index]);
            }

            _totalLength = _cumulativeLength[^1];
            BakeStopOffset();
            Extended?.Invoke();
        }

        private static float ApproximateLength(Spline spline)
        {
            const int probes = 32;
            float length = 0f;
            Vector3 previous = spline.GetPoint(0f);
            for (int i = 1; i <= probes; i++)
            {
                Vector3 current = spline.GetPoint((float)i / probes);
                length += Vector3.Distance(previous, current);
                previous = current;
            }
            return length;
        }

        /// <summary>
        /// Moving-average pass over raw extracted centroids. Removes single-point noise
        /// from imperfect mesh extraction before it can cause Catmull-Rom overshoot
        /// (a lone noisy centroid can otherwise dip the spline below/above real terrain).
        /// </summary>
        private static List<Vector3> SmoothControlPoints(List<Vector3> points, int window)
        {
            if (window <= 0) return points;

            var result = new List<Vector3>(points.Count);
            for (int i = 0; i < points.Count; i++)
            {
                int lo = Mathf.Max(0, i - window);
                int hi = Mathf.Min(points.Count - 1, i + window);

                Vector3 sum = Vector3.zero;
                for (int j = lo; j <= hi; j++) sum += points[j];
                result.Add(sum / (hi - lo + 1));
            }
            return result;
        }

        /// <summary>
        /// CRITICAL: vertical and deck colliders describe the SAME physical track from two
        /// angles — they are NOT sequential path segments, and must never both be fed to the
        /// stitcher together (doing so makes it walk the deck centerline forward, then the
        /// vertical centerline backward, producing a path roughly twice the real length that
        /// reverses direction halfway through — seen as the train drifting back and forth
        /// then settling rotated ~90° at the reversal point).
        ///
        /// Correct priority: if ANY vertical pieces exist, use ONLY their centerlines (stitched
        /// together if there happen to be several sequential vertical pieces). Deck centerlines
        /// are the fallback, used only when no vertical piece was found at all.
        /// </summary>
        private List<Vector3> ExtractAndStitchCenterline()
        {
            var verticalPieces = new List<List<Vector3>>();
            var deckPieces = new List<List<Vector3>>();

            foreach (MeshCollider collider in _railColliders ?? Array.Empty<MeshCollider>())
            {
                ExtractedCenterline extracted = TrainWayPointExtractor.ExtractCenterline(collider);
                (extracted.IsVertical ? verticalPieces : deckPieces).Add(extracted.Points);
            }

            List<List<Vector3>> chosenPieces = verticalPieces.Count > 0 ? verticalPieces : deckPieces;

            return TrainWayStitcher.Stitch(chosenPieces);
        }

        private void BakeCumulativeLength()
        {
            _cumulativeLength = new double[_points.Length];
            _cumulativeLength[0] = 0f;

            for (int i = 1; i < _points.Length; i++)
                _cumulativeLength[i] = _cumulativeLength[i - 1] + Vector3.Distance(_points[i - 1], _points[i]);

            _totalLength = _cumulativeLength[^1];
        }

        /// <summary>
        /// StopOffset = _totalLength - _endHoldbackMeters, clamped to [0, _totalLength]. Full
        /// track geometry stays intact past this point — TrainAuthority just treats reaching
        /// this offset as "the end", so bogies/couplings sitting slightly ahead of the locomotive
        /// still sample REAL terrain instead of ExtrapolateAfterEnd's straight-line guess.
        /// </summary>
        private void BakeStopOffset()
        {
            _stopOffset = System.Math.Clamp(_totalLength - _endHoldbackMeters, 0d, _totalLength);

            if (_endHoldbackMeters > _totalLength)
                Debug.LogWarning(
                    $"[TrainPath] '{name}': _endHoldbackMeters ({_endHoldbackMeters}m) exceeds route length " +
                    $"({_totalLength:F1}m) — clamped StopOffset to 0.", this);
        }

        /// <summary>
        /// RouteDistanceMeters = StopOffset minus the locomotive's own projected offset, since the train is placed by
        /// hand and almost never sits at offset 0. Reads only _train.transform.position: OriginPathOffset isn't baked
        /// yet (TrainAuthority's Awake, order -600, runs after this one at -700) and Netcode spawn comes later still.
        /// This keeps the value available as soon as TrainPath registers, for the loading-screen briefing.
        /// Clamped at 0 so a train parked past StopOffset prints "0 m".
        /// </summary>
        private void BakeRouteDistance()
        {
            // With stations, the briefing "route" is the first leg: start-station stop to station 1 stop (the world is
            // endless beyond that). No train needed — after a restart it isn't in the scene yet.
            if (_railroad != null && _railroad.TryGetStopPoint(0, out Vector3 startStop) && _railroad.TryGetStopPoint(1, out Vector3 firstStop))
            {
                _routeDistanceMeters = Mathf.Max(0f, GetOffsetAtPosition(firstStop) - GetOffsetAtPosition(startStop));
                return;
            }

            if (_train == null)
            {
                Debug.LogWarning(
                    $"[TrainPath] '{name}': _train not assigned — RouteDistanceMeters falls back to " +
                    "the full StopOffset (measured from the route's raw start), which overstates the " +
                    "trip whenever the locomotive isn't parked at offset 0. Assign the locomotive's " +
                    "TrainAuthority in the Inspector for an honest distance.", this);
                _routeDistanceMeters = (float)_stopOffset;
                return;
            }

            float trainStartOffset = GetOffsetAtPosition(_train.transform.position);
            _routeDistanceMeters = (float)System.Math.Max(0d, _stopOffset - trainStartOffset);
        }

        /// <summary>
        /// Arc-length-uniform resampling, NOT parameter-uniform: Catmull-Rom's parameter speed isn't constant, so
        /// equal t-steps give unevenly spaced points, and consumers stepping GetPosition(offset) by a constant amount
        /// per tick (TrainBogie, TrainPassenger, TrainRelativeSync) would jitter. Oversample densely by t, accumulate
        /// real arc length, then walk it in exact 'step' increments.
        /// </summary>
        private static List<Vector3> CatmullRomResample(List<Vector3> control, float step)
        {
            List<Vector3> dense = DenseCatmullRomSample(control, step);
            return ResampleByArcLength(dense, step);
        }

        /// <summary>
        /// Dense subdivision count per control segment — a resolution budget for the arc-length integration,
        /// independent of the final spacing.
        /// </summary>
        private const int DenseSubstepsPerSegment = 32;

        private static List<Vector3> DenseCatmullRomSample(List<Vector3> control, float step)
        {
            var dense = new List<Vector3>();
            int segments = control.Count - 1;

            for (int i = 0; i < segments; i++)
            {
                Vector3 p0 = control[Mathf.Max(i - 1, 0)];
                Vector3 p1 = control[i];
                Vector3 p2 = control[i + 1];
                Vector3 p3 = control[Mathf.Min(i + 2, control.Count - 1)];

                for (int s = 0; s < DenseSubstepsPerSegment; s++)
                {
                    float t = (float)s / DenseSubstepsPerSegment;
                    dense.Add(CatmullRomPoint(p0, p1, p2, p3, t));
                }
            }

            dense.Add(control[^1]);
            return dense;
        }

        /// <summary>
        /// Walks the dense samples' real accumulated arc length in even 'step' increments, lerping between the
        /// bracketing samples. This is what guarantees uniform world-space spacing.
        /// </summary>
        private static List<Vector3> ResampleByArcLength(List<Vector3> dense, float step)
        {
            var denseCumLength = new float[dense.Count];
            denseCumLength[0] = 0f;
            for (int i = 1; i < dense.Count; i++)
                denseCumLength[i] = denseCumLength[i - 1] + Vector3.Distance(dense[i - 1], dense[i]);

            float totalLength = denseCumLength[^1];
            int outputCount = Mathf.Max(2, Mathf.CeilToInt(totalLength / step) + 1);

            var result = new List<Vector3>(outputCount);
            int denseIndex = 0;

            for (int i = 0; i < outputCount; i++)
            {
                float targetLength = Mathf.Min(i * step, totalLength);

                while (denseIndex < dense.Count - 2 && denseCumLength[denseIndex + 1] < targetLength)
                    denseIndex++;

                float segStart = denseCumLength[denseIndex];
                float segLength = Mathf.Max(denseCumLength[denseIndex + 1] - segStart, 0.0001f);
                float localT = Mathf.Clamp01((targetLength - segStart) / segLength);

                result.Add(Vector3.Lerp(dense[denseIndex], dense[denseIndex + 1], localT));
            }

            return result;
        }

        private static Vector3 CatmullRomPoint(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float t2 = t * t;
            float t3 = t2 * t;

            return 0.5f * (
                2f * p1 +
                (-p0 + p2) * t +
                (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 +
                (-p0 + 3f * p1 - 3f * p2 + p3) * t3
            );
        }

        /// <summary>
        /// True once the path has been fully traversed and the offset is clamped at StopOffset.
        /// </summary>
        public bool IsAtPathEnd => _isAtPathEnd;

        /// <summary>
        /// Where the locomotive stops, in meters along the full route: _totalLength minus _endHoldbackMeters.
        /// The track itself is never shortened, so cars/bogies ahead of the locomotive still sample real terrain.
        /// </summary>
        public float StopOffset => (float)_stopOffset;

        /// <summary>StopOffset at full precision, for the locomotive's own motion.</summary>
        public double StopOffsetD => _stopOffset;

        /// <summary>
        /// Honest trip distance in meters: StopOffset minus where the locomotive actually starts (see BakeRouteDistance).
        /// Falls back to plain StopOffset if _train isn't assigned.
        /// </summary>
        public float RouteDistanceMeters => _routeDistanceMeters;

        /// <summary>
        /// Full route length in meters, NOT reduced by _endHoldbackMeters. Used to detect whether a projected
        /// offset landed exactly on a geometry boundary.
        /// </summary>
        public float TotalLength => (float)_totalLength;

        /// <summary>
        /// Extrapolates linearly past the path ends instead of clamping: cars/bogies near the route start can have
        /// slightly negative offsets at spawn, and clamping collapsed them onto _points[0]. The locomotive's own
        /// offset is clamped separately (ClampTrainOffset).
        /// </summary>
        public Vector3 GetPosition(double offset)
        {
            if (offset < 0f) return ExtrapolateBeforeStart(offset);
            if (offset >= _totalLength) return ExtrapolateAfterEnd(offset);

            int index = FindSegmentIndex(offset);
            return InterpolateAt(index, offset);
        }

        public Quaternion GetRotation(double offset)
        {
            if (offset < 0f) return ComputeForwardRotation(0, 0f);
            if (offset >= _totalLength) return ComputeForwardRotation(_points.Length - 2, 1f);

            int index = FindSegmentIndex(offset);
            float localT = SegmentLocalT(index, offset);
            return ComputeForwardRotation(index, localT);
        }

        private Quaternion ComputeForwardRotation(int index, float localT)
        {
            Vector3 forward = ComputeForward(index, localT);
            Vector3 up = ComputeSmoothedUp(index, localT);
            if (forward == Vector3.zero) return Quaternion.identity;
            return Quaternion.LookRotation(forward, up);
        }

        private Vector3 ExtrapolateBeforeStart(double offset)
        {
            Vector3 direction = (_points[1] - _points[0]).normalized;
            return _points[0] + direction * (float)offset; // Offset is negative, so this walks backward.
        }

        private Vector3 ExtrapolateAfterEnd(double offset)
        {
            Vector3 direction = (_points[^1] - _points[^2]).normalized;
            return _points[^1] + direction * (float)(offset - _totalLength);
        }

        /// <summary>
        /// Clamps to StopOffset — for the locomotive's own movement only. GetPosition/GetRotation extrapolate
        /// instead (see GetPosition). TrainAuthority calls this on its accumulated offset before publishing it.
        /// </summary>
        public double ClampTrainOffset(double offset)
        {
            if (offset < 0f)
            {
                _isAtPathEnd = false;
                return 0d;
            }

            if (offset >= _stopOffset)
            {
                _isAtPathEnd = true;
                return _stopOffset;
            }

            _isAtPathEnd = false;
            return offset;
        }

        /// <summary>
        /// Reverse of GetPosition: finds the path offset (meters) whose point is closest to
        /// Reverse of GetPosition: the path offset (meters) closest to worldPosition. Coarse scan over points, then
        /// segment projection around the winner. O(n) is fine: called once per object, never per frame.
        /// </summary>
        public float GetOffsetAtPosition(Vector3 worldPosition)
        {
            if (_points == null || _points.Length < 2) return 0f;

            int nearestIndex = 0;
            float nearestSqrDist = float.MaxValue;

            for (int i = 0; i < _points.Length; i++)
            {
                float sqrDist = (_points[i] - worldPosition).sqrMagnitude;
                if (sqrDist < nearestSqrDist)
                {
                    nearestSqrDist = sqrDist;
                    nearestIndex = i;
                }
            }

            return RefineOffsetNearIndex(nearestIndex, worldPosition);
        }

        /// <summary>
        /// Horizontal (XZ) distance from worldPosition to the track axis and the axis height at that point. O(n) scan:
        /// fine per footstep, not per frame.
        /// </summary>
        public bool TryGetAxisDistance(Vector3 worldPosition, out float horizontalDistance, out float axisHeight)
        {
            horizontalDistance = float.MaxValue;
            axisHeight = 0f;
            if (_points == null || _points.Length < 2) return false;

            var p = new Vector2(worldPosition.x, worldPosition.z);
            int nearest = 0;
            float nearestSqr = float.MaxValue;
            for (int i = 0; i < _points.Length; i++)
            {
                float sqr = (new Vector2(_points[i].x, _points[i].z) - p).sqrMagnitude;
                if (sqr >= nearestSqr) continue;
                nearestSqr = sqr;
                nearest = i;
            }

            float bestSqr = float.MaxValue;
            for (int s = Mathf.Max(nearest - 1, 0); s <= Mathf.Min(nearest, _points.Length - 2); s++)
            {
                Vector3 a = _points[s], b = _points[s + 1];
                var ab = new Vector2(b.x - a.x, b.z - a.z);
                float t = ab.sqrMagnitude < 0.0001f ? 0f : Mathf.Clamp01(Vector2.Dot(p - new Vector2(a.x, a.z), ab) / ab.sqrMagnitude);
                Vector3 projected = Vector3.Lerp(a, b, t);
                float sqr = (new Vector2(projected.x, projected.z) - p).sqrMagnitude;
                if (sqr >= bestSqr) continue;
                bestSqr = sqr;
                axisHeight = projected.y;
            }
            horizontalDistance = Mathf.Sqrt(bestSqr);
            return true;
        }

        /// <summary>
        /// Projects onto the two segments adjacent to the coarse nearest point, giving a continuous offset instead
        /// of snapping to the resample step.
        /// </summary>
        private float RefineOffsetNearIndex(int nearestIndex, Vector3 worldPosition)
        {
            double bestOffset = _cumulativeLength[nearestIndex];
            float bestSqrDist = (_points[nearestIndex] - worldPosition).sqrMagnitude;

            TryRefineSegment(nearestIndex - 1, worldPosition, ref bestOffset, ref bestSqrDist);
            TryRefineSegment(nearestIndex, worldPosition, ref bestOffset, ref bestSqrDist);

            return (float)bestOffset;
        }

        private void TryRefineSegment(int segmentIndex, Vector3 worldPosition, ref double bestOffset, ref float bestSqrDist)
        {
            if (segmentIndex < 0 || segmentIndex >= _points.Length - 1) return;

            Vector3 a = _points[segmentIndex];
            Vector3 b = _points[segmentIndex + 1];
            Vector3 ab = b - a;
            float abSqrLength = ab.sqrMagnitude;
            if (abSqrLength < 0.0001f) return;

            float t = Mathf.Clamp01(Vector3.Dot(worldPosition - a, ab) / abSqrLength);
            Vector3 projected = a + ab * t;
            float sqrDist = (projected - worldPosition).sqrMagnitude;

            if (sqrDist < bestSqrDist)
            {
                bestSqrDist = sqrDist;
                bestOffset = _cumulativeLength[segmentIndex] + (_cumulativeLength[segmentIndex + 1] - _cumulativeLength[segmentIndex]) * t;
            }
        }

        private int FindSegmentIndex(double lengthAlongPath)
        {
            int lo = 0, hi = _cumulativeLength.Length - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (_cumulativeLength[mid] <= lengthAlongPath) lo = mid;
                else hi = mid - 1;
            }
            return Mathf.Clamp(lo, 0, _points.Length - 2);
        }

        private Vector3 InterpolateAt(int index, double lengthAlongPath)
        {
            float localT = SegmentLocalT(index, lengthAlongPath);
            return Vector3.Lerp(_points[index], _points[index + 1], localT);
        }

        private float SegmentLocalT(int index, double lengthAlongPath)
        {
            double segStart = _cumulativeLength[index];
            double segLength = System.Math.Max(_cumulativeLength[index + 1] - segStart, 0.0001d);
            return (float)((lengthAlongPath - segStart) / segLength); // local remainder: precise at any route length
        }

        /// <summary>
        /// Blends this segment's forward toward the next one's by localT. A per-segment constant forward jumped at
        /// every boundary and, through a wheel's heightOffset lever arm, read as constant jitter.
        /// </summary>
        private Vector3 ComputeForward(int index, float localT)
        {
            Vector3 currentDir = RawSegmentForward(index);
            Vector3 nextDir = RawSegmentForward(Mathf.Min(index + 1, _points.Length - 2));

            Vector3 blended = Vector3.Slerp(currentDir, nextDir, Mathf.Clamp01(localT));
            return blended.sqrMagnitude > 0.0001f ? blended.normalized : Vector3.forward;
        }

        private Vector3 RawSegmentForward(int index)
        {
            int next = Mathf.Min(index + 1, _points.Length - 1);
            Vector3 dir = _points[next] - _points[index];
            return dir.sqrMagnitude > 0.0001f ? dir.normalized : Vector3.forward;
        }

        /// <summary>
        /// Averages up vectors from neighboring segment directions so pitch doesn't snap where slope changes sharply.
        /// Only the center sample uses sub-segment localT; the window's smoothing dwarfs the rest.
        /// </summary>
        private Vector3 ComputeSmoothedUp(int index, float localT)
        {
            Vector3 upSum = Vector3.zero;
            int samples = 0;

            for (int offset = -_upVectorSmoothingWindow; offset <= _upVectorSmoothingWindow; offset++)
            {
                int i = Mathf.Clamp(index + offset, 0, _points.Length - 2);
                float sampleLocalT = offset == 0 ? localT : 0f;
                Vector3 forward = ComputeForward(i, sampleLocalT);
                Vector3 right = Vector3.Cross(Vector3.up, forward);

                if (right.sqrMagnitude < 0.0001f) continue;

                Vector3 up = Vector3.Cross(forward, right.normalized).normalized;
                upSum += up;
                samples++;
            }

            return samples > 0 ? (upSum / samples).normalized : Vector3.up;
        }
    }
}