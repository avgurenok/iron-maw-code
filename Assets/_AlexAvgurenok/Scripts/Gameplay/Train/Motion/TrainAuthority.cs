using Avgurenok.API;
using Unity.Scripting.LifecycleManagement;
using System;
using System.Linq;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Host controls train movement along a path.
    /// Clients receive motion parameters and reproduce position deterministically.
    /// </summary>
    [DefaultExecutionOrder(-600)]
    [RequireComponent(typeof(Rigidbody))]
    [RequireComponent(typeof(TrainPressureSystem))]
    [RuntimeSingle]
    public class TrainAuthority : NetworkBehaviour, IRuntimable
    {
        [Header("Path")]
        [SerializeField] private TrainPath _path;

        [Header("Motion")]
        [SerializeField] private float _speed = 8.5f;

        /// <summary>Nominal cruise speed — audio normalizes CurrentSpeed against this.</summary>
        public float NominalSpeed => _speed;

        /// <summary>Lowest pressure that still gives the nominal speed (the knee); below it the train slows linearly to 0 (BoilerSpeed).</summary>
        public float NominalPressure => _nominalPressure;

        /// <summary>Seconds of the speed smoothing (1 / _speedChangeRate): how long the train coasts after the boiler dies.</summary>
        public float SpeedSmoothSeconds => 1f / Mathf.Max(0.01f, _speedChangeRate);

        /// <summary>
        /// Speed ceiling: full ADVANCE at full pressure. Used as the speedometer's scale end so it
        /// stays honest after tweaking _speed or the boost.
        /// </summary>
        public float MaxSpeed => _speed * Mathf.Max(1f, _boostSpeedMultiplier);

        [Header("Route End")]
        [Tooltip("Speed (m/s) below which a train at the end of the built track counts as stuck there " +
                 "and the error is logged. The route is endless; reaching its end is a bug.")]
        [SerializeField] private float _routeEndStopSpeedThreshold = 0.05f;
        [Tooltip("Deceleration (m/s²) used to roll up to the end of the built track. Speed is capped at " +
                 "sqrt(2·a·remaining), so from any speed the train stops exactly at StopOffset " +
                 "instead of overshooting the rails on SmoothDamp inertia.")]
        [SerializeField, Min(0.1f)] private float _routeEndBrakeDeceleration = 1.5f;

        [Header("Pressure Coupling")]
        [Tooltip("Knee of the speed curve: full base speed from this pressure up, linear slowdown to 0 below it. " +
                 "Low = the train holds speed almost until the fire dies, then drops sharply.")]
        [SerializeField] private float _nominalPressure = 15f;
        [Tooltip("Speed multiplier at max throttle (+1) and full pressure.")]
        [SerializeField] private float _boostSpeedMultiplier = 1.6f;
        [Tooltip("How fast speed changes when pressure/throttle changes (SmoothDamp, smooth time = 1 / rate).")]
        [SerializeField] private float _speedChangeRate = 2f;
        [Tooltip("Slowing down (lever to Stop, pressure drop) is this many times faster than speeding up.")]
        [SerializeField, Min(1f)] private float _brakeRateMultiplier = 1.6f;
        [Tooltip("Station autopilot acceleration (departure pull-out), m/s².")]
        [SerializeField, Min(0.1f)] private float _autopilotAccel = 3f;

        [Header("Boarding Zones (read-only, auto-collected)")]
        [Tooltip(
            "All boarding zone trigger colliders: cars, ladders, gangways. " +
            "Always auto-collected from child TrainBoardingZones in Awake — manual edits in the " +
            "Inspector are overwritten at startup (see CollectBoardingZonesIfNeeded).")]
        [SerializeField] private Collider[] _boardingZoneColliders;

        // Zone components themselves; ResolveBestAnchorAt needs each zone's TrainCarAnchor.
        private TrainBoardingZone[] _boardingZones;

        // Parallel arrays: surface zone i owns _surfaceZoneColliders[i].
        private TrainSurfaceZone[] _surfaceZones = Array.Empty<TrainSurfaceZone>();
        private Collider[][] _surfaceZoneColliders = Array.Empty<Collider[]>();

        /// <summary>
        /// True if worldPos is inside any boarding zone collider. Uses ClosestPoint, so it requires
        /// convex colliders (Box / Sphere / Capsule / Convex Mesh).
        /// </summary>
        public bool IsInsideAnyBoardingZone(Vector3 worldPos)
            => IsInsideAnyCollider(_boardingZoneColliders, worldPos, out _);

        /// <summary>True if worldPos is inside a boarding zone collider or at most slack meters outside one.</summary>
        public bool IsWithinBoardingZones(Vector3 worldPos, float slack)
        {
            float sqrSlack = Mathf.Max(slack * slack, 0.0001f);
            foreach (Collider col in _boardingZoneColliders)
            {
                if (col != null && (col.ClosestPoint(worldPos) - worldPos).sqrMagnitude <= sqrSlack) return true;
            }
            return false;
        }

        /// <summary>
        /// Floor under worldPos (foot position). False if the point is not on the train at all (snow);
        /// otherwise the first matching TrainSurfaceZone's material, or Metal by default. Footsteps and
        /// landings share this one call so "on the train" and "which floor" never disagree.
        /// </summary>
        public bool TryGetFloorSurfaceAt(Vector3 worldPos, out GroundSurface surface)
        {
            surface = GroundSurface.Metal;
            if (!IsInsideAnyBoardingZone(worldPos)) return false;

            for (int i = 0; i < _surfaceZones.Length; i++)
            {
                if (_surfaceZones[i] == null) continue;
                if (!IsInsideAnyCollider(_surfaceZoneColliders[i], worldPos, out _)) continue;

                surface = _surfaceZones[i].Surface;
                break;
            }
            return true;
        }

        /// <summary>
        /// ClosestPoint-based containment test over a set of colliders (a zone can span several).
        /// </summary>
        private static bool IsInsideAnyCollider(Collider[] colliders, Vector3 worldPos, out Vector3 closestPoint)
        {
            foreach (Collider col in colliders)
            {
                if (col == null) continue;

                Vector3 closest = col.ClosestPoint(worldPos);
                if ((closest - worldPos).sqrMagnitude < 0.0001f)
                {
                    closestPoint = closest;
                    return true;
                }
            }
            closestPoint = worldPos;
            return false;
        }

        /// <summary>
        /// Returns the TrainCarAnchor of the highest-priority boarding zone containing worldPos, or null.
        /// The coupling gap overlaps neighboring car zones on purpose, so a mid-jump player resolves to
        /// the coupling. Equal priorities tie-break by the closest anchor, because collection order is
        /// arbitrary and would otherwise drag the player with the wrong car.
        /// </summary>
        public TrainCarAnchor ResolveBestAnchorAt(Vector3 worldPos)
        {
            TrainCarAnchor best = null;
            float bestSqrDist = float.MaxValue;

            foreach (TrainBoardingZone zone in _boardingZones)
            {
                if (zone == null || zone.Anchor == null) continue;

                if (!IsInsideAnyCollider(zone.ZoneColliders, worldPos, out Vector3 closestPointOverall))
                {
                    continue;
                }

                float sqrDist = (zone.Anchor.transform.position - worldPos).sqrMagnitude;

                bool higherPriority = best == null || zone.Anchor.Priority > best.Priority;
                bool tiedButCloser = zone.Anchor.Priority == (best?.Priority ?? int.MinValue) && sqrDist < bestSqrDist;

                if (higherPriority || tiedButCloser)
                {
                    best = zone.Anchor;
                    bestSqrDist = sqrDist;
                }
            }
            return best;
        }

        /// <summary>Overload for collider-based callers (TrainBoardingZone).</summary>
        public TrainCarAnchor ResolveBestAnchorAt(Collider other) => ResolveBestAnchorAt(other.transform.position);

        /// <summary>
        /// Current train speed in units/sec. _currentSpeed is only written on the server, so pure
        /// clients read their locally smoothed copy instead.
        /// </summary>
        public float CurrentSpeed => IsServer ? _currentSpeed : _clientSmoothedSpeed;

        /// <summary>All boarding zone colliders of this train.</summary>
        public ReadOnlySpan<Collider> BoardingZoneColliders => _boardingZoneColliders;

        /// <summary>
        /// Locomotive offset along the path in meters; every car/bogie samples this plus its own fixed
        /// distance. Interpolated through a ring buffer of fixed-step samples (like Rigidbody
        /// interpolation) so it is immune to render dt jitter and short frame spikes. Clients interpolate server-stamped
        /// snapshots on the NGO server clock instead. Float view for logic/UI; poses use CurrentPathOffsetD.
        /// </summary>
        public float CurrentPathOffset => (float)CurrentPathOffsetD;

        /// <summary>Full-precision CurrentPathOffset: everything that places the consist on the rails samples this.</summary>
        public double CurrentPathOffsetD => IsSpawned && !IsServer ? ClientOffset() : InterpolateBufferedOffset();

        /// <summary>
        /// Distance of NEW track covered since the start, in meters: a monotonic high-water mark of the
        /// path offset, so rolling back or re-covering old track doesn't count. Feeds the odometer.
        /// The server is authoritative; clients take the max of the network value and their local
        /// high-water so the drum never jitters between packets or turns backward.
        /// </summary>
        public float TraveledDistance => IsServer
            ? _traveledHighWater
            : Mathf.Max(_traveledDistance.Value, _traveledHighWater);

        /// <summary>Shared baked path — bogies/couplings sample this directly instead of the train's own transform.</summary>
        public TrainPath Path => _path;

        /// <summary>
        /// Resolves anchor IDs (byte) to Transforms for TrainPassenger/TrainRelativeSync. Required on
        /// the same GameObject; missing it is logged as an error in Awake.
        /// </summary>
        public TrainAnchorRegistry AnchorRegistry => _anchorRegistry;

        private TrainAnchorRegistry _anchorRegistry;

        /// <summary>True once BeginGameplay() has fired — before that ComputeTargetSpeed is forced to 0.</summary>
        public bool HasBegunGameplay => _hasBegunGameplay.Value;

        /// <summary>
        /// Server-only: lets the train move for the first time; until then target speed is 0 regardless
        /// of pressure. Idempotent. SmoothDamp handles the launch ramp from 0.
        /// </summary>
        public void BeginGameplay()
        {
            if (!IsServer) return;
            if (_hasBegunGameplay.Value) return;

            _hasBegunGameplay.Value = true;
        }

        /// <summary>
        /// Server-only station autopilot for arrival/dwell/departure. While on, StationDirector sets the
        /// speed instead of the boiler and lever: cruise at cruiseSpeed and stop exactly at stopAtOffset
        /// with at most decel m/s². Pressure is held by TrainPressureSystem.Server_SetStationHold.
        /// Safe to call every tick.
        /// </summary>
        public void Server_SetAutopilot(float cruiseSpeed, double stopAtOffset, float decel)
        {
            if (!IsServer) return;
            _autopilot = true;
            _autopilotSpeed = Mathf.Max(0f, cruiseSpeed);
            _autopilotStopOffset = stopAtOffset;
            _autopilotDecel = Mathf.Max(0.05f, decel);
        }

        /// <summary>Server-only: hand control back to the boiler and lever. Speed keeps smoothing without a jolt.</summary>
        public void Server_ReleaseAutopilot()
        {
            if (!IsServer) return;
            _autopilot = false;
        }

        public bool IsOnAutopilot => _autopilot;

        /// <summary>
        /// Server cheat: jumps the locomotive to a path offset with its speed intact. Drops the render history so the
        /// consist does not glide across the skipped distance. Callers keep the offset inside the built track.
        /// </summary>
        public void Server_Teleport(double offset)
        {
            if (!IsServer) return;
            _localOffset = _path != null ? _path.ClampTrainOffset(offset) : offset;
            _historyCount = 0;
            PushHistorySample(_localOffset);
            _teleportCount++; // clients drop their snapshot buffer instead of gliding across the jump
            PublishMotion();
            Debug.Log($"[{nameof(TrainAuthority)}] Teleported to path offset {_localOffset:F0} m.", this);
        }

        /// <summary>
        /// Cheat (TrainCheats.SpeedMultiplier): boiler-driven speed multiplier between stations.
        /// Station autopilot and route-end braking ignore it.
        /// </summary>
        [NoAutoStaticsCleanup]
        public static float Server_CheatSpeedMultiplier { get; set; } = 1f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Server_CheatSpeedMultiplier = 1f;

        /// <summary>Server-only: offset without render delay, for logic (station triggers), not visuals.</summary>
        public float ServerPathOffset => (float)_localOffset;

        /// <summary>Server-only: full-precision ServerPathOffset.</summary>
        public double ServerPathOffsetD => _localOffset;

        /// <summary>Server-only: current (unsmoothed) speed.</summary>
        public float ServerSpeed => _currentSpeed;

        private bool _autopilot;
        private float _autopilotSpeed;
        private double _autopilotStopOffset = double.PositiveInfinity;
        private float _autopilotDecel = 1f;

        private Rigidbody _rigidbody;

        /// <summary>
        /// One server fixed step: path offset (double: float has a 2 mm ULP at 16-32 km, 4 mm past 32 km), stamped with
        /// the NGO server time of that step so clients interpolate on the server's clock instead of dead-reckoning.
        /// </summary>
        public struct MotionSnapshot : INetworkSerializeByMemcpy
        {
            public double Offset;
            public double ServerTime;
            public float Speed;
            public int TeleportCount;
        }

        private readonly NetworkVariable<MotionSnapshot> _motion = new(default,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

        private int _teleportCount;
        // Host: NGO ServerTime minus Time.unscaledTimeAsDouble, measured outside FixedUpdate; a fixed step's server time =
        // its fixedUnscaledTime + this (several fixed steps of one frame get distinct, evenly spaced stamps).
        private double _hostClockOffset;

        // Public for UI on clients.
        public NetworkVariable<float> SyncSpeed = new(0f,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

        // Forces target speed to 0 until BeginGameplay().
        private readonly NetworkVariable<bool> _hasBegunGameplay = new(false,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

        // Traveled distance (see TraveledDistance), published in TraveledPublishStep increments, not every tick.
        private readonly NetworkVariable<float> _traveledDistance = new(0f,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

        private const float TraveledPublishStep = 0.5f;
        private float _traveledHighWater;

        private readonly Lazy<IRuntimeRegistry> _runtimeRegistry =
            new Lazy<IRuntimeRegistry>(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        // Fixed-step offset history for interpolation. Sized well beyond 2 samples so a slow render
        // frame (e.g. 33 ms at 30 fps vs a 20 ms fixed step) never runs off the buffer.
        private const int OffsetHistoryCapacity = 32;
        private readonly double[] _historyTimes = new double[OffsetHistoryCapacity];
        private readonly double[] _historyOffsets = new double[OffsetHistoryCapacity];
        private int _historyWriteIndex;
        private int _historyCount;

        [Tooltip(
            "How far behind real time the rendered offset trails, in seconds. Must exceed the " +
            "longest render frame you need to smooth through — 0.12s comfortably covers frame " +
            "times down to ~15fps with margin to spare, and also absorbs brief frame-time spikes " +
            "(stutters shorter than this delay never produce a visible teleport). Raise further if " +
            "stutter is still visible at very low framerates; lower for less input/visual latency " +
            "if you only need to support smooth high framerates.")]
        [SerializeField] private float _renderDelaySeconds = 0.12f;

        [Header("Client Interpolation")]
        [Tooltip(
            "MINIMUM client interpolation delay (s) behind the estimated server time. The live delay adapts to the " +
            "measured arrival jitter (up to 1 s on a bursty link); late packets are bridged by extrapolation and the " +
            "inertial follower. Clean link: client trails the host's displayed train by ~5-15 ms.")]
        [SerializeField] [Min(0f)] private float _clientInterpolationDelay = 0.1f;

        [Tooltip("Server publishes a motion snapshot every N fixed steps (2 = 25 Hz at a 50 Hz fixed step). Linear " +
                 "interpolation between them is exact at constant speed; teleports publish at once.")]
        [SerializeField] [Min(1)] private int _publishEverySteps = 2;
        private int _publishCountdown;

        // Client render clock (server-time units) chases desired = estimated server now - adaptive delay, at a rate
        // within +-10% (a delay change never stops or lurches the train; jump only beyond RenderClockSnapSeconds).
        // Server now = local unscaled time - the lateness floor (p10 of recent arrivals, smoothed), so bursty arrivals
        // (reliable resends, TCP on WebSocket) do not shake the clock. The delay covers the arrival spread
        // (DelayQuantile - floor) plus the publish interval: rises in ~0.5 s, relaxes over ~4 s. Measured on Relay + 50/40 ms + 2% loss:
        // arrivals in bursts up to 600 ms apart, 18 snapshots at once.
        private const double RenderClockGain = 1.0;          // rate tweak per second of clock error
        private const double RenderClockMaxRateTweak = 0.1;
        private const double RenderClockSnapSeconds = 2.0;
        private const double MaxInterpolationDelay = 1.0;
        // Arrival-lateness quantile the delay covers; later arrivals are bridged by extrapolation + the follower (train
        // motion is predictable). 0.95 = no extrapolation but 0.65 s lag on a bad link.
        private const double DelayQuantile = 0.7;
        private const double DelayMargin = 0.02;
        private const double MaxExtrapolationSeconds = 1.0; // past the newest snapshot: physics extrapolation, then hold
        private const int LatenessWindow = 64;
        private readonly double[] _lateness = new double[LatenessWindow];
        private readonly double[] _latenessScratch = new double[LatenessWindow];
        private int _latenessCount, _latenessWrite;
        private double _latenessFloor, _latenessFloorTarget;
        private double _delayTarget, _delay, _publishInterval = 0.04;
        private double _renderClock;
        private bool _renderClockValid;

        // Client body = a follower of the buffered/extrapolated target with inertia: it moves by the target's own
        // increment plus a correction velocity (critically damped spring on the error, bounded accel). Late data never
        // stops it dead or yanks it: the error bleeds off through speed. Never backward while the target moves forward;
        // a stopped target may pull it back at creep speed (blockage stop after an over-long extrapolation).
        private const double CorrectionOmega = 3.0;       // rad/s, settles in ~1.5 s
        private const double CorrectionMaxAccel = 2.0;    // m/s^2 of correction on top of the target's own motion
        private const double CreepBackSpeed = 0.5;        // m/s
        private const double SnapMeters = 8.0;            // error beyond this: snap (teleport-sized)
        private double _clientOffset, _clientTargetPrev, _clientCorrectionSpeed;
        private bool _clientFollowerValid;

        // Client-only snapshot ring, ordered by ServerTime.
        private const int SnapshotCapacity = 64;
        private readonly MotionSnapshot[] _snapshots = new MotionSnapshot[SnapshotCapacity];
        private int _snapshotWriteIndex;
        private int _snapshotCount;
        private int _clientTeleportCount;
        private int _clientExtrapolatedSamples; // diagnostics (TrainOffsetProbe): render time ran past the newest snapshot
        private int _clientResyncs;    // diagnostics (TrainMotionProbe): follower snapped (error > SnapMeters, not teleports)
        private int _clientHeldFrames; // diagnostics: target held at newest + MaxExtrapolationSeconds (data stall)

        private double _localOffset; // true accumulated distance, advances in FixedUpdate only (double: see MotionSnapshot)

        private float _currentSpeed;
        private float _speedVelocity; // SmoothDamp internal state (server)

        // Client-only: SyncSpeed is a per-tick step function on clients; smoothing it removes jitter.
        private float _clientSmoothedSpeed;
        private float _clientSpeedVelocity;

        // One error per stop at the end of the built track; re-armed once the track grows.
        private bool _outOfTrackReported;

        private TrainPressureSystem _pressureSystem;

        private void Awake()
        {
            _rigidbody = GetComponent<Rigidbody>();

            // A train recreated on restart is a prefab copy and can't reference scene objects; find the path.
            if (_path == null) _path = FindAnyObjectByType<TrainPath>();

            // Only caching here; anchor IDs are read later at runtime, after every Awake has run.
            _anchorRegistry = GetComponent<TrainAnchorRegistry>();
            if (_anchorRegistry == null)
            {
                Debug.LogError(
                    $"[TrainAuthority] '{name}': no TrainAnchorRegistry on the same GameObject. " +
                    "Add one — TrainPassenger/TrainRelativeSync cannot resolve anchor IDs without it.", this);
            }

            // Kinematic: PhysX tracks position for raycasts/triggers/contacts; the path drives movement.
            _rigidbody.isKinematic = true;
            _rigidbody.interpolation = RigidbodyInterpolation.None;
            _rigidbody.useGravity = false;

            CollectBoardingZonesIfNeeded();

            // TrainPath runs at -700, so its points are already built.
            DetectPathDirection();
        }

        /// <summary>
        /// +1 if increasing path offset moves toward the train's nose, -1 if the baked path runs the
        /// other way. TrainBogie/TrainCoupling multiply their auto-derived offsets by this.
        /// </summary>
        public float DirectionSign => _directionSign;

        private float _directionSign = 1f;

        /// <summary>
        /// This train's path offset at scene placement. Every bogie/coupling offset is measured relative
        /// to it, so CurrentPathOffset must start here rather than at 0 or the whole consist shifts.
        /// </summary>
        public float OriginPathOffset => _originPathOffset;

        private float _originPathOffset;

        /// <summary>
        /// Caches the origin path offset and compares a short path probe to transform.forward to get
        /// the direction sign. Runs once; both values are fixed for the session.
        /// </summary>
        private void DetectPathDirection()
        {
            if (_path == null) return;

            const float probeDistance = 1f;
            _originPathOffset = _path.GetOffsetAtPosition(transform.position);

            Vector3 pointBehind = _path.GetPosition(Mathf.Max(0f, _originPathOffset - probeDistance));
            Vector3 pointAhead = _path.GetPosition(_originPathOffset + probeDistance);
            Vector3 pathDirection = pointAhead - pointBehind;

            _directionSign = Vector3.Dot(pathDirection, transform.forward) >= 0f ? 1f : -1f;

            if (_directionSign < 0f)
            {
                Debug.LogError(
                    $"[TrainAuthority] '{name}': baked path runs OPPOSITE to the train's forward. " +
                    "Motion is not sign-corrected — the train will drive backwards and the whole consist " +
                    "will mirror around its origin. Flip the train in the scene, or re-stitch the path.", this);
            }
        }

        /// <summary>
        /// Always re-collects child TrainBoardingZones so _boardingZones and _boardingZoneColliders stay
        /// in sync. Reads colliders via GetComponentsInChildren, not zone.ZoneColliders, because this
        /// Awake (-600) runs before TrainBoardingZone's Awake populates that property.
        /// </summary>
        private void CollectBoardingZonesIfNeeded()
        {
            _boardingZones = GetComponentsInChildren<TrainBoardingZone>();

            _boardingZoneColliders = _boardingZones
                .SelectMany(zone => zone.GetComponentsInChildren<Collider>(includeInactive: false))
                .Where(col => col.isTrigger)
                .ToArray();

            if (_boardingZoneColliders.Length == 0)
            {
                Debug.LogWarning(
                    $"[TrainAuthority] '{name}': no boarding zone colliders found. " +
                    "Add TrainBoardingZone components to children.", this);
            }

            _surfaceZones = GetComponentsInChildren<TrainSurfaceZone>();
            _surfaceZoneColliders = _surfaceZones.Select(zone => zone.CollectColliders()).ToArray();
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            if (IsServer)
            {
                // Start fully still; the gameplay gate ramps speed up later.
                SyncSpeed.Value = 0f;
                // Start from the train's scene position on the route (see OriginPathOffset).
                _localOffset = _originPathOffset;
                MeasureHostClock();
                PublishMotion();
            }
            else
            {
                _snapshotWriteIndex = 0;
                _snapshotCount = 0;
                _renderClockValid = false;
                _clientTeleportCount = _motion.Value.TeleportCount;
                PushSnapshot(_motion.Value);
                _motion.OnValueChanged += OnMotionChanged;
                _localOffset = _motion.Value.Offset;
            }

            // Late join: distance traveled before us arrives over the network.
            _traveledHighWater = Mathf.Max(_traveledDistance.Value, (float)(_localOffset - _originPathOffset));
            _historyWriteIndex = 0;
            _historyCount = 0;
            PushHistorySample(_localOffset);

            _runtimeRegistry.Value.Register(this);

            _pressureSystem = GetComponent<TrainPressureSystem>();
            _currentSpeed = 0f;
            _clientSmoothedSpeed = SyncSpeed.Value;

            EnsureProximityFocusSources();
        }

        /// <summary>
        /// The train must keep the world loaded around itself, not just around players: bogies raycast
        /// the rail every FixedUpdate, and an unloaded rail chunk drops the train through the map.
        /// Added in code because car count changes with consist layout and a missed prefab toggle is easy.
        /// </summary>
        private void EnsureProximityFocusSources()
        {
            CollectBoardingZonesIfNeeded();
            if (_boardingZones == null) return;

            foreach (TrainBoardingZone zone in _boardingZones)
            {
                if (zone == null || zone.Anchor == null) continue;

                GameObject anchorObject = zone.Anchor.gameObject;
                if (anchorObject.GetComponent<ProximityFocusSource>() == null)
                {
                    anchorObject.AddComponent<ProximityFocusSource>();
                }
            }
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _motion.OnValueChanged -= OnMotionChanged;

            if (_runtimeRegistry.IsValueCreated)
            {
                _runtimeRegistry.Value.Unregister(this);
            }
        }

        // Offset advances only in FixedUpdate. Rendering reads CurrentPathOffset, interpolated on the
        // same clock (Time.fixedTime) the samples were stamped with.
        private void FixedUpdate()
        {
            if (!IsSpawned) return;

            if (IsServer)
            {
                ServerFixedStep();
            }
            else
            {
                ClientFixedStep();
            }

            PushHistorySample(_localOffset);
            TrackTraveledDistance();

            // Sync kinematic rb so PhysX sees correct contact normals for items resting on the train.
            _rigidbody.MovePosition(transform.position);
            _rigidbody.MoveRotation(transform.rotation);
        }

        private void TrackTraveledDistance()
        {
            // High-water mark: rolling back lowers _localOffset but not the distance traveled.
            float traveled = (float)(_localOffset - _originPathOffset);
            if (traveled > _traveledHighWater) _traveledHighWater = traveled;

            if (IsServer && _traveledHighWater - _traveledDistance.Value >= TraveledPublishStep)
            {
                _traveledDistance.Value = _traveledHighWater;
            }
        }

        private void PushHistorySample(double offset)
        {
            _historyTimes[_historyWriteIndex] = Time.fixedTimeAsDouble;
            _historyOffsets[_historyWriteIndex] = offset;
            _historyWriteIndex = (_historyWriteIndex + 1) % OffsetHistoryCapacity;
            _historyCount = Mathf.Min(_historyCount + 1, OffsetHistoryCapacity);
        }

        /// <summary>
        /// Samples the offset history at (now - _renderDelaySeconds), blending between recorded samples.
        /// </summary>
        private double InterpolateBufferedOffset()
        {
            if (_historyCount == 0) return _localOffset;
            if (_historyCount == 1) return _historyOffsets[NewestIndex()];

            // Anchored to Time.fixedTime (the clock the samples carry), plus the frame's progress into the
            // current step. Bare fixedTime stands still in Update between steps, so the train rendered
            // 0 or a whole step per frame; the clamp keeps a frame spike from reading past the newest sample.
            double stepProgress = Math.Clamp(Time.timeAsDouble - Time.fixedTimeAsDouble, 0d, Time.fixedDeltaTime);
            double renderTime = Time.fixedTimeAsDouble + stepProgress - _renderDelaySeconds;
            return SampleHistoryAt(renderTime);
        }

        private int NewestIndex() => (_historyWriteIndex - 1 + OffsetHistoryCapacity) % OffsetHistoryCapacity;
        private int OldestIndex() => (_historyWriteIndex - _historyCount + OffsetHistoryCapacity) % OffsetHistoryCapacity;

        private double SampleHistoryAt(double renderTime)
        {
            int newest = NewestIndex();
            int oldest = OldestIndex();

            if (renderTime >= _historyTimes[newest])
            {
                // Stall longer than the whole buffer: extrapolate briefly instead of freezing, capped.
                double overrun = Math.Min(renderTime - _historyTimes[newest], 0.25d);
                return _historyOffsets[newest] + SyncSpeed.Value * overrun;
            }
            if (renderTime <= _historyTimes[oldest]) return _historyOffsets[oldest];

            // Linear scan back from newest; the buffer is small.
            int idx = newest;
            for (int step = 0; step < _historyCount - 1; step++)
            {
                int prevIdx = (idx - 1 + OffsetHistoryCapacity) % OffsetHistoryCapacity;
                if (_historyTimes[prevIdx] <= renderTime && renderTime <= _historyTimes[idx])
                {
                    double span = _historyTimes[idx] - _historyTimes[prevIdx];
                    double t = span > 0d ? (renderTime - _historyTimes[prevIdx]) / span : 0d;
                    return _historyOffsets[prevIdx] + (_historyOffsets[idx] - _historyOffsets[prevIdx]) * t;
                }
                idx = prevIdx;
            }

            return _historyOffsets[newest]; // unreachable given the bounds checks above
        }

        private void ServerFixedStep()
        {
            float targetSpeed = ComputeTargetSpeed();
            if (_autopilot)
            {
                // SmoothDamp's lag would overshoot the stop point; follow the sqrt(2·a·d) curve with bounded accel.
                float rate = targetSpeed < _currentSpeed ? _autopilotDecel * 1.5f : _autopilotAccel;
                _currentSpeed = Mathf.MoveTowards(_currentSpeed, targetSpeed, rate * Time.fixedDeltaTime);
                _speedVelocity = 0f;
            }
            else
            {
                _currentSpeed = Mathf.SmoothDamp(_currentSpeed, targetSpeed, ref _speedVelocity,
                    SpeedSmoothTime(targetSpeed < _currentSpeed), float.MaxValue, Time.fixedDeltaTime);
            }

            _localOffset += _currentSpeed * Time.fixedDeltaTime;
            if (_autopilot && _localOffset >= _autopilotStopOffset)
            {
                // The stop point is hard; smoothing may not roll past it.
                _localOffset = Math.Max(_autopilotStopOffset, _localOffset - _currentSpeed * Time.fixedDeltaTime);
                _currentSpeed = 0f;
                _speedVelocity = 0f;
            }
            if (_path != null)
            {
                // Clamp _localOffset itself: unclamped history let interpolation extrapolate past the rails.
                _localOffset = _path.ClampTrainOffset(_localOffset);
                if (_path.IsAtPathEnd) _currentSpeed = 0f;
            }
            SyncSpeed.Value = _currentSpeed;
            if (--_publishCountdown <= 0)
            {
                _publishCountdown = _publishEverySteps;
                PublishMotion();
            }

            ReportOutOfTrack();
        }

        private void Update()
        {
            if (!IsSpawned) return;
            if (IsServer) MeasureHostClock();
            else AdvanceRenderClock();
        }

        private void AdvanceRenderClock()
        {
            if (_snapshotCount == 0) return;
            double now = Time.unscaledTimeAsDouble;
            double dt = Time.unscaledDeltaTime;
            _latenessFloor += (_latenessFloorTarget - _latenessFloor) * (1d - Math.Exp(-dt / 1.0));
            _delay += (_delayTarget - _delay) * (1d - Math.Exp(-dt / (_delayTarget > _delay ? 0.5 : 4.0)));
            double desired = now - _latenessFloor - _delay;
            double error = desired - _renderClock;
            if (!_renderClockValid || Math.Abs(error) > RenderClockSnapSeconds)
            {
                _renderClock = desired;
                _renderClockValid = true;
            }
            else
            {
                _renderClock += dt * (1d + Math.Clamp(error * RenderClockGain, -RenderClockMaxRateTweak, RenderClockMaxRateTweak));
            }
            StepFollower(dt);
        }

        // Client, per arrival: lateness = local time - server stamp (constant offset + one-way delay + queueing).
        private void RecordArrival(in MotionSnapshot s, double previousNewestStamp)
        {
            double lateness = Time.unscaledTimeAsDouble - s.ServerTime;
            _lateness[_latenessWrite] = lateness;
            _latenessWrite = (_latenessWrite + 1) % LatenessWindow;
            _latenessCount = Math.Min(_latenessCount + 1, LatenessWindow);
            if (previousNewestStamp > 0d && s.ServerTime > previousNewestStamp)
                _publishInterval += (Math.Min(s.ServerTime - previousNewestStamp, 0.2) - _publishInterval) * 0.1;

            Array.Copy(_lateness, _latenessScratch, _latenessCount);
            Array.Sort(_latenessScratch, 0, _latenessCount);
            double high = _latenessScratch[Math.Min(_latenessCount - 1, (int)(DelayQuantile * _latenessCount))];
            _latenessFloorTarget = _latenessScratch[(int)(0.1 * _latenessCount)];
            if (_latenessCount == 1) _latenessFloor = _latenessFloorTarget;
            double spread = Math.Max(0d, high - _latenessFloorTarget);
            _delayTarget = Math.Clamp(spread + _publishInterval + Time.unscaledDeltaTime + DelayMargin,
                _clientInterpolationDelay, MaxInterpolationDelay);
            if (_delay <= 0d) _delay = _delayTarget;
        }

        private void StepFollower(double dt)
        {
            double target = SampleClientOffset(_renderClock);
            if (!_clientFollowerValid || dt <= 0d)
            {
                _clientOffset = _clientTargetPrev = target;
                _clientCorrectionSpeed = 0d;
                _clientFollowerValid = true;
                return;
            }

            double targetStep = target - _clientTargetPrev;
            _clientTargetPrev = target;
            double targetSpeed = targetStep / dt;
            if (targetSpeed <= 0.05) _clientCorrectionSpeed = Math.Max(_clientCorrectionSpeed, -CreepBackSpeed);
            double step = targetStep + _clientCorrectionSpeed * dt;
            if (targetSpeed > 0.05 && step < 0d) step = 0d; // ahead of a moving target: wait for it, never roll back
            _clientOffset += step;

            double error = target - _clientOffset;
            if (Math.Abs(error) > SnapMeters)
            {
                _clientResyncs++;
                _clientOffset = target;
                _clientCorrectionSpeed = 0d;
                return;
            }
            double accel = CorrectionOmega * CorrectionOmega * error - 2d * CorrectionOmega * _clientCorrectionSpeed;
            _clientCorrectionSpeed += Math.Clamp(accel, -CorrectionMaxAccel, CorrectionMaxAccel) * dt;
        }

        private double ClientOffset() => _clientFollowerValid ? _clientOffset : SampleClientOffset(ClientRenderTime());

        // Outside FixedUpdate both clocks are this frame's values; see _hostClockOffset.
        private void MeasureHostClock()
        {
            if (NetworkManager != null) _hostClockOffset = NetworkManager.ServerTime.Time - Time.unscaledTimeAsDouble;
        }

        private void PublishMotion()
        {
            _motion.Value = new MotionSnapshot
            {
                Offset = _localOffset,
                // fixedUnscaledTime: server time of THIS fixed step, not of the frame that ran it.
                ServerTime = Time.fixedUnscaledTimeAsDouble + _hostClockOffset,
                Speed = _currentSpeed,
                TeleportCount = _teleportCount,
            };
        }

        /// <summary>
        /// The route is endless: StationDirector streams track ahead and stops the train at every station. A train
        /// standing at the end of the built track means that chain stalled; it waits there and moves on once the
        /// track grows. The game used to end here, which hid the bug behind a "route completed" panel.
        /// </summary>
        private void ReportOutOfTrack()
        {
            if (_path == null) return;
            if (!_path.IsAtPathEnd)
            {
                _outOfTrackReported = false;
                return;
            }
            if (_outOfTrackReported || Mathf.Abs(_currentSpeed) > _routeEndStopSpeedThreshold) return;

            _outOfTrackReported = true;
            _runtimeRegistry.Value.TryGetFirst(out StationDirector stations);
            Debug.LogError(
                $"[{nameof(TrainAuthority)}] '{name}' ran out of built track at {_localOffset:F0} m " +
                $"(path {_path.TotalLength:F0} m). The route must never end: is StationDirector " +
                $"{(stations == null ? "missing" : stations.isActiveAndEnabled ? "stuck" : "disabled")}?", this);
        }

        private float SpeedSmoothTime(bool slowingDown)
        {
            float rate = Mathf.Max(0.01f, _speedChangeRate);
            if (slowingDown) rate *= _brakeRateMultiplier;
            return 1f / rate;
        }

        private float ComputeTargetSpeed()
        {
            // Session not started yet (start door still locked).
            if (!_hasBegunGameplay.Value) return 0f;

            // Route ends here; SmoothDamp turns this into a coast-to-stop.
            if (_path != null && _path.IsAtPathEnd) return 0f;

            float brakeLimit = RouteEndBrakeLimit();

            // Station: speed is scripted, boiler and lever don't participate.
            if (_autopilot)
            {
                float remaining = (float)Math.Max(0d, _autopilotStopOffset - _localOffset);
                float stopLimit = Mathf.Sqrt(2f * _autopilotDecel * remaining);
                return Mathf.Min(_autopilotSpeed, stopLimit, brakeLimit);
            }

            if (_pressureSystem == null) return Mathf.Min(_speed, brakeLimit);

            float pressure = _pressureSystem.CurrentPressure;
            float throttle = _pressureSystem.NormalizedThrottle;

            float speed = BoilerSpeed(_speed, _nominalPressure, _boostSpeedMultiplier, pressure, throttle);
            return Mathf.Min(speed * Server_CheatSpeedMultiplier, brakeLimit);
        }

        /// <summary>Pure pressure/throttle -> speed (m/s) formula, shared with the Fuel Catalog's leg estimate.</summary>
        public static float BoilerSpeed(float baseSpeed, float nominalPressure, float boost, float pressure, float throttle)
        {
            // Dead boiler → train coasts to zero regardless of throttle.
            if (pressure <= 0f) return 0f;

            // Pressure 0→nominal maps speed 0→base linearly.
            float pressureRatio = Mathf.Clamp01(pressure / Mathf.Max(0.01f, nominalPressure));

            // Throttle maps -1→0→+1 to STOP→base→boost. STOP is a full standstill.
            float throttleMultiplier = throttle >= 0f
                ? Mathf.Lerp(1f, boost, throttle)
                : 1f + throttle;

            return baseSpeed * pressureRatio * throttleMultiplier;
        }

        /// <summary>Highest speed from which the train can still stop at StopOffset.</summary>
        private float RouteEndBrakeLimit()
        {
            if (_path == null) return float.MaxValue;
            float remaining = (float)Math.Max(0d, _path.StopOffsetD - _localOffset);
            return Mathf.Sqrt(2f * _routeEndBrakeDeceleration * remaining);
        }

        /// <summary>
        /// Client: the rendered offset is the inertial follower (StepFollower, per frame in Update) of the snapshot buffer
        /// sampled at _renderClock (AdvanceRenderClock). Fixed steps just copy it. Smoothed speed is for UI only.
        /// </summary>
        private void ClientFixedStep()
        {
            _clientSmoothedSpeed = Mathf.SmoothDamp(_clientSmoothedSpeed, SyncSpeed.Value, ref _clientSpeedVelocity,
                SpeedSmoothTime(SyncSpeed.Value < _clientSmoothedSpeed), float.MaxValue, Time.fixedDeltaTime);
            _localOffset = ClientOffset();
        }

        private double ClientRenderTime()
        {
            if (_renderClockValid) return _renderClock;
            return _snapshotCount > 0 ? _snapshots[SnapshotIndex(_snapshotCount - 1)].ServerTime : 0d;
        }

        private void OnMotionChanged(MotionSnapshot previous, MotionSnapshot current)
        {
            if (current.TeleportCount != _clientTeleportCount)
            {
                // Teleport (train.skip/park, warp): no glide across the jump.
                _clientTeleportCount = current.TeleportCount;
                _snapshotCount = 0;
                _clientFollowerValid = false;
            }
            double previousNewest = _snapshotCount > 0 ? _snapshots[SnapshotIndex(_snapshotCount - 1)].ServerTime : 0d;
            RecordArrival(current, previousNewest);
            PushSnapshot(current);
        }

        private void PushSnapshot(MotionSnapshot s)
        {
            if (_snapshotCount > 0)
            {
                ref MotionSnapshot newest = ref _snapshots[SnapshotIndex(_snapshotCount - 1)];
                if (s.ServerTime < newest.ServerTime) return; // stale; reliable delivery keeps order, guard anyway
                if (s.ServerTime == newest.ServerTime) { newest = s; return; } // same step republished (teleport)
            }
            _snapshots[_snapshotWriteIndex] = s;
            _snapshotWriteIndex = (_snapshotWriteIndex + 1) % SnapshotCapacity;
            _snapshotCount = Mathf.Min(_snapshotCount + 1, SnapshotCapacity);
        }

        // i = 0 oldest .. _snapshotCount - 1 newest.
        private int SnapshotIndex(int i) => (_snapshotWriteIndex - _snapshotCount + i + 2 * SnapshotCapacity) % SnapshotCapacity;

        private double SampleClientOffset(double renderTime)
        {
            if (_snapshotCount == 0) return _localOffset;
            MotionSnapshot newest = _snapshots[SnapshotIndex(_snapshotCount - 1)];
            if (_snapshotCount == 1 || renderTime >= newest.ServerTime)
            {
                // Late packet: extrapolate with the last measured speed AND acceleration (a braking train keeps braking
                // and stops instead of coasting on), up to MaxExtrapolationSeconds; real-time units, like the stamps.
                double slope = newest.Speed, accel = 0d;
                if (_snapshotCount > 1)
                {
                    MotionSnapshot prev = _snapshots[SnapshotIndex(_snapshotCount - 2)];
                    double dt = newest.ServerTime - prev.ServerTime;
                    if (dt > 1e-4) slope = (newest.Offset - prev.Offset) / dt;
                    if (_snapshotCount > 2 && dt > 1e-4)
                    {
                        MotionSnapshot prev2 = _snapshots[SnapshotIndex(_snapshotCount - 3)];
                        double dt0 = prev.ServerTime - prev2.ServerTime;
                        if (dt0 > 1e-4)
                            accel = Math.Clamp((slope - (prev.Offset - prev2.Offset) / dt0) / (0.5d * (dt + dt0)), -10d, 3d);
                    }
                }
                double overrun = Math.Max(0d, renderTime - newest.ServerTime);
                if (overrun > 0d) _clientExtrapolatedSamples++;
                if (overrun > MaxExtrapolationSeconds) { overrun = MaxExtrapolationSeconds; _clientHeldFrames++; }
                // Never reverse by extrapolation: stop where the speed reaches zero.
                if (accel * slope < 0d) overrun = Math.Min(overrun, -slope / accel);
                double offset = newest.Offset + slope * overrun + 0.5d * accel * overrun * overrun;
                return _path != null ? Math.Min(offset, _path.StopOffsetD) : offset;
            }

            MotionSnapshot oldest = _snapshots[SnapshotIndex(0)];
            if (renderTime <= oldest.ServerTime) return oldest.Offset;

            // Binary search for the pair around renderTime.
            int lo = 0, hi = _snapshotCount - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (_snapshots[SnapshotIndex(mid)].ServerTime <= renderTime) lo = mid;
                else hi = mid;
            }
            MotionSnapshot a = _snapshots[SnapshotIndex(lo)];
            MotionSnapshot b = _snapshots[SnapshotIndex(hi)];
            double span = b.ServerTime - a.ServerTime;
            if (span <= 0d) return b.Offset;
            double secant = (b.Offset - a.Offset) / span;
            // Monotone cubic (PCHIP): velocity is continuous across snapshots, so accel/brake ramps read like the host's
            // instead of a 25 Hz velocity staircase (client jerk was 5-8x the host's); never overshoots = never backward.
            double ma = lo > 0 ? PchipTangent(_snapshots[SnapshotIndex(lo - 1)], a, b) : secant;
            double mb = hi < _snapshotCount - 1 ? PchipTangent(a, b, _snapshots[SnapshotIndex(hi + 1)]) : secant;
            double t = (renderTime - a.ServerTime) / span;
            double t2 = t * t, t3 = t2 * t;
            return (2d * t3 - 3d * t2 + 1d) * a.Offset + (t3 - 2d * t2 + t) * span * ma
                 + (-2d * t3 + 3d * t2) * b.Offset + (t3 - t2) * span * mb;
        }

        // Fritsch-Butland weighted harmonic mean of the neighbouring secants (scipy's pchip); 0 at a slope sign change
        // or a standstill. The newest snapshot uses its incoming secant, the same slope the late-packet extrapolation uses.
        private static double PchipTangent(in MotionSnapshot prev, in MotionSnapshot cur, in MotionSnapshot next)
        {
            double h0 = cur.ServerTime - prev.ServerTime, h1 = next.ServerTime - cur.ServerTime;
            if (h0 <= 0d || h1 <= 0d) return 0d;
            double d0 = (cur.Offset - prev.Offset) / h0, d1 = (next.Offset - cur.Offset) / h1;
            if (d0 * d1 <= 0d) return 0d;
            return 3d * (h0 + h1) / ((2d * h1 + h0) / d0 + (h1 + 2d * h0) / d1);
        }
    }
}