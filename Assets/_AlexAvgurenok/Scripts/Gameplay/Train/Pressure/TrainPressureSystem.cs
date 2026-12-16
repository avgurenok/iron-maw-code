using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Host-authoritative steam pressure simulation.
    ///
    /// Pressure zones:
    ///   0          Dead — train stopped, blizzard closes in
    ///   1–30       Critical — gauge in red, fire dims
    ///   31–60      Normal — working range
    ///   61–99      High — train faster, orange zone (still PressureZone.Normal)
    ///   &gt;100       Overheat — relief valve hisses, the excess bleeds off gradually
    ///
    /// Overflow: internally the boiler holds up to _maxPressure + _overflowCapacity, but only the clamped
    /// value goes out (CurrentPressure, gauge, sound, speed). Overfeeding is never silently discarded at
    /// feed time; the excess is bled off visibly by the relief valve. _maxPressure is also the overheat
    /// threshold — one number, one scale.
    ///
    /// Fuel feed: FurnaceInteractable calls Server_AddFuel() with the item's value from FuelRules.
    ///
    /// Throttle: TrainAuthority reads NormalizedThrottle and CurrentPressure each frame. ThrottleLever
    /// writes the throttle via Server_SetThrottle only after verifying the sender holds the lever; that
    /// authority lives on the lever.
    ///
    /// Sync contract: everything presentation may read is a server-written NetworkVariable. Never
    /// recompute it from the inspector fields — those are per-client prefab copies, and a live host tweak
    /// would split the crew's readouts. Simulation internals (_targetPressure, _boilerPressure and its
    /// overflow, horn vent window) stay server-only.
    ///
    /// A dead boiler is never a fuel penalty: fuel always counts in full. Its cost is warmth (PlayerWarmth: the train
    /// stops heating its crew below the critical zone).
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    [RuntimeSingle]
    public class TrainPressureSystem : NetworkBehaviour, IRuntimable
    {
        // Server-authoritative tuning — never read these on a client.

        [Header("Pressure Limits")]
        [Tooltip("Display ceiling: the gauge's full scale and the maximum the outside world sees " +
                 "(CurrentPressure, speed, sound). Also the overheat threshold: anything above lives in overflow and hisses.")]
        [SerializeField, Range(0f, 100f)] private float _maxPressure = 100f;
        [Tooltip("How much the boiler can hold ABOVE the scale. Not a bonus reserve: the excess is constantly bled " +
                 "by the relief valve (_reliefValveDrainRate), and normal drain also feeds from it, so the crew rides " +
                 "part of the overfeed and the rest whistles away. 0 = everything above the scale is cut instantly.")]
        [SerializeField, Range(0f, 200f)] private float _overflowCapacity = 100f;
        [SerializeField, Range(0f, 40f)] private float _criticalThreshold = 30f;

        [Header("Drain Rates (pressure/sec)")]
        [Tooltip("Passive drain at neutral throttle — the cost of simply holding the road.")]
        [SerializeField] private float _baseDrainRate = 1.2f;
        [Tooltip("Additional drain per unit of ADVANCE throttle (0–1). Restraining is free — see ThrottleDrainFor.")]
        [SerializeField] private float _throttleDrainMultiplier = 3.0f;
        [Tooltip("Fraction of passive drain that remains at full RESTRAIN. Not proportional to speed: a coasting " +
                 "boiler still needs keeping alive, otherwise crawling would be nearly free. " +
                 "0.55 at base 0.6 = 0.33/s crawling vs 0.6/s cruising.")]
        [SerializeField, Range(0.1f, 1f)] private float _idleDrainFraction = 0.55f;

        [Header("Overheat Relief Valve")]
        [Tooltip("Pressure per second vented while the boiler is above the scale. A tax on overfeeding: the valve " +
                 "only lowers the boiler to _maxPressure, never below. With _overflowCapacity = 100, " +
                 "8/s burns a full overflow in about 12 seconds.")]
        [SerializeField] private float _reliefValveDrainRate = 8f;

        [Header("Pressure Rise Smoothing")]
        [Tooltip("SmoothDamp speed for pressure rising (lower = more inertia).")]
        [SerializeField] private float _riseSpeed = 4f;
        [Tooltip("SmoothDamp speed for pressure falling.")]
        [SerializeField] private float _fallSpeed = 2f;

        // Fuel values live on the item prefabs (HeldItemBase, FuelRules): IRON MAW -> Balance -> Fuel Catalog.

        [Header("Gauge Notification")]
        [Tooltip("Minimum pressure change that fires OnPressureChanged. Prevents per-frame DOTween spam.")]
        [SerializeField] private float _notifyThreshold = 0.5f;

        [Header("Session Start")]
        [Tooltip("Boiler pressure at spawn. Set here rather than in the NetworkVariable constructor, since Unity doesn't " +
                 "serialize the private readonly field. Balance rule: startingPressure + fuel lying by the firebox " +
                 "should fit within _maxPressure + _overflowCapacity; beyond that, fuel is lost instantly.")]
        [SerializeField, Range(0f, 100f)] private float _startingPressure = 40f;

        [Header("Overheat Warning")]
        [Tooltip("Centre-screen alarm, once per session on every machine, the first time the furnace overheats. A line break splits lines.")]
        [SerializeField, TextArea] private string _overheatWarning =
            "WARNING: FURNACE OVERHEATED.\nFUEL CONSUMPTION IS INCREASED\nWHILE THE RELIEF VALVE IS OPEN.";
        [SerializeField] private Color _overheatWarningInk = new(0.66f, 0.14f, 0.11f, 1f);
        [SerializeField, Min(1f)] private float _overheatWarningSeconds = 12f;

        private bool _overheatWarned;
        private bool _overheatWarnPending;

        private readonly NetworkVariable<float> _pressure = new(
            75f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<float> _throttle = new(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<bool> _reliefValveOpen = new(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // Gates passive drain (see BeginGameplay). Coal feed stays active
        // regardless: priming the boiler during onboarding is intended.
        private readonly NetworkVariable<bool> _hasBegunGameplay = new(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // Zone is replicated instead of re-derived per client: one verdict for the crew, and OnZoneChanged fires everywhere.
        private readonly NetworkVariable<PressureZone> _zone = new(
            PressureZone.Normal, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // Where the gauge settles once the fed fuel has fully arrived (the server's smoothing target, gauge-clamped).
        private readonly NetworkVariable<float> _predictedPressure = new(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        /// <summary>Pressure the boiler is settling to: CurrentPressure once the smoothing catches up. Drain is frozen before the session, so it is exact there.</summary>
        public float PredictedPressure => Mathf.Max(_predictedPressure.Value, _pressure.Value);

        // Pressure/sec burned by the regulator alone. Only dirties when the lever moves.
        private readonly NetworkVariable<float> _throttleDrain = new(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // Everything bleeding right now: base + regulator + relief valve + whistle.
        private readonly NetworkVariable<float> _totalDrain = new(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        /// <summary>
        /// Current pressure 0–MaxPressure, read by TrainAuthority, gauges and VFX. Never exceeds MaxPressure even
        /// when the boiler is overfed; overflow only shows as the Overheat zone, open valve and higher total drain,
        /// so overfeeding costs fuel instead of speeding up the train.
        /// </summary>
        public float CurrentPressure => _pressure.Value;

        /// <summary>Throttle position –1 to +1. Read by TrainAuthority.</summary>
        public float NormalizedThrottle => _throttle.Value;

        /// <summary>True while the relief valve is open (overheat state).</summary>
        public bool IsReliefValveOpen => _reliefValveOpen.Value;

        /// <summary>Zone as the server ruled it — identical on every machine, thresholds never re-derived locally.</summary>
        public PressureZone CurrentZone => _zone.Value;

        /// <summary>
        /// Pressure/sec burned by the current regulator position on top of passive drain. 0 at neutral, while drain
        /// is frozen, and across the whole RESTRAIN half — so never read 0 as "lever centered"; check the throttle.
        /// </summary>
        public float ThrottleDrainPerSecond => _throttleDrain.Value;

        /// <summary>Total pressure/sec leaving the boiler: passive + regulator + relief valve + whistle.</summary>
        public float TotalDrainPerSecond => _totalDrain.Value;

        /// <summary>Gauge full-scale. Prefab constant, deliberately not networked — see class summary.</summary>
        public float MaxPressure => _maxPressure;

        /// <summary>Top of the Critical zone: below it the train stops heating its crew in full (PlayerWarmth).</summary>
        public float CriticalThreshold => _criticalThreshold;

        /// <summary>
        /// Server-only: pressure the boiler is heading to (fuel already fed, drain already paid), unclamped by the gauge.
        /// The dead-end check plans with it, since the published value lags behind the smoothing.
        /// </summary>
        public float Server_TargetPressure => _targetPressure;

        /// <summary>Server-only tuning for range estimates (RescueCoalDrop): drain per second at a lever position.</summary>
        public float Server_DrainAt(float throttle) => PassiveDrainFor(throttle) + ThrottleDrainFor(throttle);

        /// <summary>True once BeginGameplay() has fired — before that, drain is frozen.</summary>
        public bool HasBegunGameplay => _hasBegunGameplay.Value;

        /// <summary>Fires on the server AND every client when pressure crosses key thresholds.</summary>
        public event Action<PressureZone> OnZoneChanged;

        /// <summary>
        /// Fires on the server AND every client when pressure changes by more than _notifyThreshold. Driven by the
        /// NetworkVariable callback so remote gauges animate too.
        /// </summary>
        public event Action<float> OnPressureChanged;

        private const float DeadEpsilon = 0.05f;

        // Keeps the telemetry NetworkVariables from re-dirtying on float noise every single frame.
        private const float TelemetryEpsilon = 0.02f;

        /// <summary>
        /// Dev-only (DevLaunchSettingsSO.InfiniteTrainFuel): each frame the target is raised to a fixed fraction
        /// of the scale, so drain never empties the boiler.
        /// </summary>
        public void Server_SetInfiniteFuel(bool enabled)
        {
            if (!IsServer) return;
            _infiniteFuel = enabled;
        }

        private bool _infiniteFuel;

        /// <summary>Cheat (TrainCheats.InfiniteFuel): same as the dev flag, but static so it survives in-place restarts.</summary>
        [NoAutoStaticsCleanup]
        public static bool Server_CheatInfiniteFuel { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Server_CheatInfiniteFuel = false;

        /// <summary>Server-only (cheats): sets the boiler to this pressure immediately, without smoothing.</summary>
        public void Server_SetPressure(float pressure)
        {
            if (!IsServer) return;
            _targetPressure = _boilerPressure = Mathf.Clamp(pressure, 0f, OverflowCeiling);
            _pressureVelocity = 0f;
        }
        private const float InfiniteFuelPressureFraction = 0.9f;

        /// <summary>
        /// Server-only: the train is in a station sequence (TrainAuthority's autopilot drives). No passive drain,
        /// no regulator surcharge. Coal is still accepted so the crew can stoke up.
        /// </summary>
        public void Server_SetStationHold(bool hold)
        {
            if (!IsServer) return;
            _stationHold.Value = hold;
        }

        /// <summary>True while a station holds drain (replicated, so UI can show it).</summary>
        public bool IsStationHold => _stationHold.Value;

        private readonly NetworkVariable<bool> _stationHold = new(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        /// <summary>
        /// Server-only: starts passive drain. Before this the boiler holds its pressure
        /// indefinitely, so a long pre-game pause costs nothing. Idempotent.
        /// </summary>
        public void BeginGameplay()
        {
            if (!IsServer) return;
            if (_hasBegunGameplay.Value) return;

            _hasBegunGameplay.Value = true;
        }

        // Server-only simulation state, never read by presentation. Both values are unclamped and may exceed
        // _maxPressure; _pressure.Value is the clamped public copy.
        private float _targetPressure;
        private float _boilerPressure;
        private float _pressureVelocity;

        private float _lastNotifiedPressure = -1f;

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            // Server seeds the authoritative starting value; clients take the replicated value
            // (writing here on a client would throw).
            if (IsServer) _pressure.Value = Mathf.Clamp(_startingPressure, 0f, _maxPressure);

            _targetPressure = _pressure.Value;
            _boilerPressure = _pressure.Value;

            _overheatWarned = false;
            _overheatWarnPending = false;

            _pressure.OnValueChanged += OnPressureSynced;
            _zone.OnValueChanged += OnZoneSynced;
            _reliefValveOpen.OnValueChanged += OnReliefValveChanged;

            // Seed the verdict before anything reads it — a late joiner must not spend a frame
            // believing the boiler is Normal while it is actually dead.
            if (IsServer) _zone.Value = ComputeZone(_boilerPressure);

            _registry.Value.Register(this);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();

            _pressure.OnValueChanged -= OnPressureSynced;
            _zone.OnValueChanged -= OnZoneSynced;
            _reliefValveOpen.OnValueChanged -= OnReliefValveChanged;

            if (_registry.IsValueCreated)
                _registry.Value.Unregister(this);
        }

        private void Update()
        {
            if (_overheatWarnPending) TryShowOverheatWarning();

            if (!IsServer || !IsSpawned) return;

            TickDrain();
            // Before the session a stoked furnace is the departure rule (ThrottleLever.IsFuelGated): the cheat fills it.
            if (_infiniteFuel || Server_CheatInfiniteFuel)
                _targetPressure = Mathf.Max(_targetPressure, _hasBegunGameplay.Value ? _maxPressure * InfiniteFuelPressureFraction : _maxPressure);
            TickReliefValve();
            SmoothPressure();
            Server_EvaluateZone();
            Server_PublishTelemetry();
        }

        private void TickDrain()
        {
            // Frozen until BeginGameplay() so onboarding fuel doesn't bleed away.
            if (!_hasBegunGameplay.Value || _stationHold.Value) return;

            float totalDrain = (PassiveDrainFor(_throttle.Value) + ThrottleDrainFor(_throttle.Value))
                               * Time.deltaTime;

            _targetPressure = Mathf.Max(0f, _targetPressure - totalDrain);
        }

        /// <summary>
        /// Regulator surcharge, shared by TickDrain and telemetry. Quadratic toward full ADVANCE.
        /// RESTRAIN costs nothing: closing the regulator holds steam rather than spending it, and slowing
        /// down for a POI shouldn't be the most expensive action.
        /// </summary>
        private float ThrottleDrainFor(float throttle) => ThrottleDrain(throttle, _throttleDrainMultiplier) * RouteColdScale();

        /// <summary>Pure regulator surcharge formula, shared with the Fuel Catalog's leg estimate.</summary>
        public static float ThrottleDrain(float throttle, float multiplier) =>
            throttle <= 0f ? 0f : throttle * multiplier * (1f + throttle);

        /// <summary>Pure passive drain formula, shared with the Fuel Catalog's leg estimate.</summary>
        public static float PassiveDrain(float throttle, float baseRate, float idleFraction) =>
            throttle >= 0f ? baseRate : baseRate * Mathf.Lerp(idleFraction, 1f, 1f + throttle);

        /// <summary>
        /// Passive drain adjusted for RESTRAIN. Deliberately not proportional to speed: it bottoms out at
        /// _idleDrainFraction so crawling isn't free. ADVANCE doesn't raise it; ThrottleDrainFor carries that.
        /// </summary>
        private float PassiveDrainFor(float throttle) => PassiveDrain(throttle, _baseDrainRate, _idleDrainFraction) * RouteColdScale();

        private StationDirector _routeStations;

        /// <summary>Route difficulty: the boiler loses more on colder (later) legs. x1 without a difficulty asset.</summary>
        private float RouteColdScale()
        {
            if ((_routeStations == null || !_routeStations.IsSpawned) && !_registry.Value.TryGetFirst(out _routeStations)) return 1f;
            RouteDifficultySO difficulty = _routeStations.Difficulty;
            float cold = difficulty != null ? difficulty.BoilerDrain(_routeStations.StationIndex) : 1f;
            // A Drain anomaly aboard burns fuel faster (both passive and throttle drain).
            // Station approach: the drain eases to zero over the last stretch before the entry portal, so no one stalls in the tunnel.
            return cold * AnomalyEffects.FuelDrainMultiplier(_registry.Value) * _routeStations.Server_ApproachDrainScale();
        }

        /// <summary>
        /// The valve opens only when the boiler is ACTUALLY above the scale (_boilerPressure, not the target),
        /// so it never vents pressure the crew hasn't seen yet. It only bleeds the excess, down to _maxPressure.
        /// TickDrain runs before it, so normal drain feeds from the overflow first and the valve takes the rest.
        /// </summary>
        private void TickReliefValve()
        {
            bool shouldBeOpen = _boilerPressure > _maxPressure + DeadEpsilon;
            if (_reliefValveOpen.Value != shouldBeOpen)
                _reliefValveOpen.Value = shouldBeOpen;

            if (_reliefValveOpen.Value)
                _targetPressure = Mathf.Max(_maxPressure, _targetPressure - _reliefValveDrainRate * Time.deltaTime);
        }

        private void SmoothPressure()
        {
            float speed = _targetPressure > _boilerPressure ? _riseSpeed : _fallSpeed;

            float smoothed = Mathf.SmoothDamp(
                _boilerPressure, _targetPressure, ref _pressureVelocity,
                1f / speed, float.MaxValue, Time.deltaTime);

            // SmoothDamp never lands on exactly 0. Without this snap PressureZone.Dead arrives late or never,
            // and the NetworkVariable keeps dirtying every frame with microscopic deltas.
            if (_targetPressure <= 0f && smoothed <= DeadEpsilon)
            {
                smoothed = 0f;
                _pressureVelocity = 0f;
            }

            _boilerPressure = Mathf.Clamp(smoothed, 0f, OverflowCeiling);

            // Publish the clamped value: while in overflow the needle sits at 100 and the variable stays clean.
            _pressure.Value = Mathf.Min(_boilerPressure, _maxPressure);
        }

        /// <summary>Absolute physical ceiling of the boiler; fuel above it is lost at feed time.</summary>
        private float OverflowCeiling => _maxPressure + _overflowCapacity;

        /// <summary>
        /// Server-only: pushes the rates the crew is allowed to see. Every write is change-gated.
        /// </summary>
        private void Server_PublishTelemetry()
        {
            if (!IsServer) return;

            // At a station the boiler doesn't pay; the panel must match what TickDrain computes.
            bool running = _hasBegunGameplay.Value && !_stationHold.Value;
            float throttleDrain = running ? ThrottleDrainFor(_throttle.Value) : 0f;
            float passiveDrain = running ? PassiveDrainFor(_throttle.Value) : 0f;
            float valveDrain = _reliefValveOpen.Value ? _reliefValveDrainRate : 0f;

            PublishRate(_predictedPressure, Mathf.Min(_targetPressure, _maxPressure));
            PublishRate(_throttleDrain, throttleDrain);
            PublishRate(_totalDrain, passiveDrain + throttleDrain + valveDrain);
        }

        // Zero is never "close enough": an alarm lingering at 0.01/s after centering the lever reads as broken.
        private static void PublishRate(NetworkVariable<float> variable, float value)
        {
            bool mustSnapToZero = value <= 0f && variable.Value != 0f;
            if (!mustSnapToZero && Mathf.Abs(variable.Value - value) < TelemetryEpsilon) return;

            variable.Value = value;
        }

        private void Server_EvaluateZone()
        {
            if (!IsServer) return;

            // Use the unclamped boiler state, otherwise Overheat would be unreachable.
            PressureZone zone = ComputeZone(_boilerPressure);
            if (zone == _zone.Value) return;

            _zone.Value = zone;
        }

        private PressureZone ComputeZone(float pressure) => pressure switch
        {
            <= DeadEpsilon => PressureZone.Dead,
            var p when p <= _criticalThreshold => PressureZone.Critical,
            var p when p <= _maxPressure => PressureZone.Normal,
            _ => PressureZone.Overheat
        };

        // Hooked to NetworkVariables (not the server-only Update) so remote gauges and zone reactions fire too.
        private void OnPressureSynced(float _, float current) => NotifyIfChanged(current);

        private void OnZoneSynced(PressureZone _, PressureZone current)
        {
            // Local, once per session, whoever fed the fuel: the zone is the server's verdict on every peer.
            if (current == PressureZone.Overheat && !_overheatWarned) _overheatWarnPending = true;
            OnZoneChanged?.Invoke(current);
        }

        // Retries every frame until this machine has its notice line (the local player may not be built yet).
        private void TryShowOverheatWarning()
        {
            if (!_registry.Value.TryGetFirst(out ContributorNotice line)) return;
            _overheatWarnPending = false;
            _overheatWarned = true;
            line.ShowAlarm(Loc.T(_overheatWarning), _overheatWarningInk, _overheatWarningSeconds);
        }

        private void NotifyIfChanged(float current)
        {
            if (Mathf.Abs(current - _lastNotifiedPressure) < _notifyThreshold) return;

            _lastNotifiedPressure = current;
            OnPressureChanged?.Invoke(current);
        }

        // Fuel entry points are plain server methods, not RPCs: a public server RPC would let any client
        // add pressure without burning fuel. The server-authoritative furnace is the only entry.

        /// <summary>
        /// The furnace's only entry: <paramref name="pressure"/> from FuelRules for the real item, always at full value
        /// (a dead boiler costs warmth, not fuel). Capped by the overflow ceiling, not the scale; the valve decides the
        /// excess's fate visibly.
        /// </summary>
        public void Server_AddFuel(float pressure)
        {
            if (!IsServer || pressure <= 0f) return;
            _targetPressure = Mathf.Min(OverflowCeiling, _targetPressure + pressure);
        }

        /// <summary>
        /// Writes the throttle. Called ONLY from ThrottleLever.SetThrottleServerRpc after it verified the sender
        /// holds the lever, so a stale EndDrag from another player can't override the driver.
        /// </summary>
        public void Server_SetThrottle(float throttleValue)
        {
            if (!IsServer) return;
            _throttle.Value = Mathf.Clamp(throttleValue, -1f, 1f);
        }

        private void OnReliefValveChanged(bool _, bool isOpen)
        {
            // Intentionally empty; subscribing MonoBehaviours handle presentation.
        }
    }

    public enum PressureZone { Dead, Critical, Normal, Overheat }
}
