using System;
using Unity.Scripting.LifecycleManagement;
using System.Collections.Generic;
using Avgurenok.API;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    public enum StationPhase : byte
    {
        /// <summary>Stopped at a station: entry gate closed and sealed, crew is free.</summary>
        Docked,
        /// <summary>Departure: crew gathered on the train, cage up, exit gate opening.</summary>
        Departing,
        /// <summary>Leg: normal play — boiler, throttle, timer, persecutor.</summary>
        Cruising,
        /// <summary>Arrival: crew gathered, cage up, entry gate opening ahead of the train.</summary>
        Arriving,
    }

    /// <summary>
    /// Stations in the game loop. Server state machine on RunSystems/Route; drives the train bound by RunSystems:
    ///
    ///   Docked(k) --lever hold STOP->MEDIUM / dev auto-start / dev auto-depart--> Departing(k)
    ///   Departing(k) --tail past the exit gate--> Cruising(k->k+1)
    ///   Cruising --nose within ArrivalTriggerDistance() of entry gate k+1--> Arriving(k+1)
    ///   Arriving(k) --train stopped at the platform--> Docked(k)
    ///
    /// Arrival:
    ///   - BEFORE the gate opens: living players off the train are teleported aboard (TrainCrewCage) and the
    ///     cage goes up (no jumping off, no climbing on the roof);
    ///   - boiler consumption freezes, the leg timer closes (arrival verdict), the persecutor stops, frustrated;
    ///   - the trigger is late: just enough to brake to approach speed and open the entry leaves
    ///     (faster than usual on arrival, _entryGateOpenSeconds);
    ///   - TrainAuthority autopilot drives: approach, stop before a still-closed gate, then stop at the platform
    ///     at the station stop point;
    ///   - tail past the entry gate -> opening sealed at once (the seal is a solid collider, no need to wait for
    ///     the leaves), cage removed, gate closes slowly;
    ///   - gate fully closed -> everything behind the station is unloaded (world and dropped items), the next leg
    ///     and station are built ahead over several frames, the persecutor despawns.
    ///
    /// Departure:
    ///   - the lever (ThrottleLever) sits at STOP and is locked from arrival on; it unlocks in depart mode once
    ///     the next leg is built, the train is fully stopped and (after the first station) the dwell has passed;
    ///   - condition: a validated lever hold STOP -> MEDIUM (longer at the first station, where it also starts
    ///     the session) | dev flag StationAutoDepart | dev AutoStartTrain at the first station;
    ///   - crew gathered and caged again, exit gate opens, autopilot rolls the train out;
    ///   - tail past the exit gate -> opening sealed (no way back in), gate closes, cage removed, boiler and
    ///     throttle back in charge, timer starts for the new leg, the persecutor spawns behind this station's
    ///     rear facade (from station PersecutorMonster.FirstStation on).
    ///
    /// Network: the server decides everything from its train offset. Only phase, station index, unload boundary,
    /// cage flag and gate flags are replicated; each machine generates/unloads the world and drives cage and
    /// gates locally from those numbers — the world is deterministic from the seed.
    [RuntimeSingle]
    public partial class StationDirector : NetworkBehaviour, IRuntimable
    {
        [Flags]
        private enum GateFlags : byte
        {
            None = 0,
            EntryOpen = 1,
            EntrySealed = 2,
            ExitOpen = 4,
            ExitSealed = 8,
        }

        [SerializeField, RequiredValue] private DevLaunchSettingsSO _devLaunch;

        [Header("Train Geometry (from root along the path, m)")]
        [Tooltip("Nose: front edge of the pilot (Pilot).")]
        [SerializeField] private float _noseOffset = 9.05f;
        [Tooltip("Tail: rear edge of the coupler (Porch_Coupler).")]
        [SerializeField] private float _tailOffset = -11.0f;

        [Header("Arrival")]
        [Tooltip("Arrival (crew gathering and gate opening) starts no earlier than this many meters before the entry " +
                 "leaves (by the nose). The actual distance is what braking and opening the leaves require.")]
        [SerializeField, Min(10f)] private float _arrivalTriggerDistance = 40f;
        [SerializeField, Min(0.5f)] private float _approachSpeed = 14f;
        [Tooltip("Speed inside the hall after the tail has passed the entry gate.")]
        [SerializeField, Min(0.5f)] private float _platformSpeed = 14f;
        [Tooltip("Autopilot deceleration, m/s². Heavy consist, soft stop.")]
        [SerializeField, Min(0.1f)] private float _decel = 4f;
        [Tooltip("Full opening travel of the entry leaves on arrival, seconds. They still close slowly.")]
        [SerializeField, Min(0.5f)] private float _entryGateOpenSeconds = 1.5f;
        [Tooltip("Clearance between nose/tail and the gate leaf plane, meters.")]
        [SerializeField, Min(0.2f)] private float _doorClearance = 1.5f;

        [Header("Approach drain buffer")]
        [Tooltip("Boiler drain starts easing off this many meters before the next station's entry portal (train center).")]
        [SerializeField, Min(1f)] private float _approachBufferMeters = 150f;
        [Tooltip("From this many meters before the portal (train center) on, the boiler drain is zero: about half the " +
                 "locomotive, so the nose is already in the tunnel.")]
        [SerializeField, Min(0f)] private float _approachZeroMeters = 35f;

        /// <summary>
        /// Server: boiler drain multiplier (0..1) near the next station. 1 beyond the buffer, smoothstep down to 0 at
        /// _approachZeroMeters before the portal, 0 from there through the tunnel. Train center = path offset.
        /// </summary>
        public float Server_ApproachDrainScale()
        {
            if (!IsServer || _train == null || _phase.Value != StationPhase.Cruising || _world == null) return 1f;
            if (!TryGetMarks(_station.Value + 1, out StationMarks next) || float.IsNaN(next.EntryPortal)) return 1f;
            float toPortal = next.EntryPortal - _train.ServerPathOffset;
            float t = Mathf.InverseLerp(_approachZeroMeters, Mathf.Max(_approachBufferMeters, _approachZeroMeters + 1f), toPortal);
            return t * t * (3f - 2f * t);
        }

#if UNITY_EDITOR
        // Play mode only: portal, buffer start, zero-drain line and the train center, to check the marks against the built station.
        private void OnDrawGizmos()
        {
            if (!Application.isPlaying || _train == null || _world == null) return;
            if (!TryGetMarks(_station.Value + 1, out StationMarks next) || float.IsNaN(next.EntryPortal)) return;
            TrainPath path = _train.Path;
            DrawMark(path, next.EntryPortal, Color.red, 40f);
            DrawMark(path, next.EntryPortal - _approachZeroMeters, Color.yellow, 30f);
            DrawMark(path, next.EntryPortal - _approachBufferMeters, Color.green, 30f);
            DrawMark(path, next.EntryDoor, Color.magenta, 20f);
            DrawMark(path, _train.ServerPathOffset, Color.cyan, 25f);
        }

        private static void DrawMark(TrainPath path, float offset, Color color, float height)
        {
            Vector3 p = path.GetPosition(offset);
            Gizmos.color = color;
            Gizmos.DrawLine(p, p + Vector3.up * height);
            Gizmos.DrawWireCube(p + Vector3.up * height * 0.5f, new Vector3(14f, height, 0.3f));
        }
#endif

        [Header("Departure")]
        [SerializeField, Min(0.5f)] private float _departSpeed = 14f;
        [Tooltip("Full opening travel of the exit leaves on departure, seconds. The train rolls up to them meanwhile.")]
        [SerializeField, Min(0.5f)] private float _exitGateOpenSeconds = 2f;
        [Tooltip("Minimum dwell before departure, seconds, so the arrival horn does not merge with departure.")]
        [SerializeField, Min(0f)] private float _minDwellSeconds = 3f;
        [Tooltip("E hold on the lever to start the session at the first station, seconds.")]
        [SerializeField, Min(0.1f)] private float _firstDepartHoldSeconds = 1.5f;
        [Tooltip("E hold on the lever to leave any later station, seconds.")]
        [SerializeField, Min(0.1f)] private float _departHoldSeconds = 0.7f;

        [Header("Persecutor")]
        [Tooltip("Leg monster (Monster_Persecutor). Empty = legs without a persecutor.")]
        [SerializeField] private PersecutorMonster _persecutorPrefab;

        [Header("Leg Rules")]
        [Tooltip("Per-leg threats, cold, loot and the dead-end crate (Settings/Route/LegRules.asset). Empty = every leg default.")]
        [SerializeField] private LegRulesSO _legRules;

        private readonly NetworkVariable<StationPhase> _phase = new(
            StationPhase.Docked, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        /// <summary>Station the phase refers to (on a leg, the one departed from).</summary>
        private readonly NetworkVariable<int> _station = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        /// <summary>Stations and legs 0.._released are unloaded everywhere.</summary>
        private readonly NetworkVariable<int> _released = new(
            -1, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<bool> _cageOn = new(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<byte> _gates = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private const byte NoLegProgress = 255;
        private const byte FullLegProgress = 100;

        /// <summary>Leg progress in percent (0..100), published in 1% steps. NoLegProgress = no leg (before the session starts).</summary>
        private readonly NetworkVariable<byte> _legProgress = new(
            NoLegProgress, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        public StationPhase Phase => _phase.Value;
        public int StationIndex => _station.Value;
        public bool IsCrewCaged => _cageOn.Value;

        /// <summary>
        /// Every machine. From the arrival trigger until the departure starts: StationIndex is this stop, so its station
        /// goods (free coal, hidden loot, advisory sheets) are laid out already while the train pulls in.
        /// </summary>
        public bool IsStopping => _phase.Value is StationPhase.Arriving or StationPhase.Docked;

        /// <summary>Leg rules asset (may be null: every leg runs the defaults).</summary>
        public LegRulesSO LegRules => _legRules;

        [NonSerialized] private LegProfile _fallbackRules;

        /// <summary>
        /// Every machine. Rules of the leg out of the current station: docked at k, departing and cruising all count as
        /// leg k, so the tutorial rules hold from the first spawn until the arrival at station 1 begins.
        /// </summary>
        public LegProfile CurrentLegRules => RulesFor(_station.Value);

        public LegProfile RulesFor(int leg) => _legRules != null ? _legRules.For(leg) : _fallbackRules ??= new LegProfile();

        /// <summary>
        /// Every machine. The station safe zone: from the start of the arrival until the departure completes and the exit
        /// seals behind the train (Cruising). Nobody can be hurt there (PlayerHealth) and the knife refuses (Knife).
        /// </summary>
        public bool IsSafeZone => _phase.Value != StationPhase.Cruising;

        /// <summary>
        /// Distance covered on the current leg, 0..1 (1 while arriving and docked). False before the session starts.
        /// Drives the cab's distance-to-station lamps.
        /// </summary>
        public bool TryGetLegProgress(out float progress)
        {
            byte value = _legProgress.Value;
            progress = value == NoLegProgress ? 0f : Mathf.Clamp01(value / (float)FullLegProgress);
            return value != NoLegProgress;
        }

        /// <summary>
        /// Every machine, from replicated state and the local train offset. True while cruising with the passed station
        /// sealed behind (exit gate fully closed, so its interior parts are released) and the train's nose more than
        /// <paramref name="leadMeters"/> short of the next arrival trigger. Drives StationSunGate.
        /// <paramref name="maxExitOpenness"/> (0..1) lets it start while the passed exit gate is still closing.
        /// </summary>
        public bool IsOpenLeg(float leadMeters, float maxExitOpenness = 0f)
        {
            if (!IsSpawned || _phase.Value != StationPhase.Cruising || _world == null) return false;
            StationSite passed = _world.GetStation(_station.Value);
            if (passed != null && passed.ExitGate != null && passed.ExitGate.Openness > maxExitOpenness) return false;
            if (!TryGetMarks(_station.Value + 1, out StationMarks next)) return true; // next station not built yet: far away
            float nose = _train.CurrentPathOffset + _noseOffset;
            float trigger = ArrivalTriggerDistance(_train.CurrentSpeed);
            return nose < next.EntryDoor - trigger - leadMeters;
        }

        /// <summary>Fires on server and clients on phase change.</summary>
        public event Action<StationPhase, int> OnPhaseChanged;

        /// <summary>Inside the current (dwell/departure) or nearest (arrival) station. Warms the player (PlayerWarmth).</summary>
        public bool IsInsideStation(Vector3 worldPosition)
        {
            if (_world == null) return false;
            StationSite site = _world.GetStation(_station.Value);
            return site != null && site.IsComplete && site.Contains(worldPosition);
        }

        /// <summary>Built station by index, or null if not built yet or already released.</summary>
        public StationSite GetSite(int index) => _world != null ? _world.GetStation(index) : null;

        private readonly struct StationMarks
        {
            public readonly float EntryDoor;   // NaN at the first station.
            public readonly float ExitDoor;
            public readonly float StopNose;
            public readonly float EntryPortal; // NaN at the first station.

            public StationMarks(float entryPortal, float entryDoor, float exitDoor, float stopNose)
            {
                EntryPortal = entryPortal;
                EntryDoor = entryDoor;
                ExitDoor = exitDoor;
                StopNose = stopNose;
            }
        }

        [Header("Music (local only)")]
        [SerializeField] private StationMusicScheduler _music = new();

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Dictionary<int, StationMarks> _marks = new();
        private readonly Queue<(HeldItemBase Item, Vector3 Cut, Vector3 Forward)> _despawnQueue = new();
        private const int DespawnsPerFrame = 6;
        private readonly List<IDisposable> _subscriptions = new();

        private RunSystems _systems;
        private TrainAuthority _train; // Null until RunSystems binds the spawned train on this machine.
        private TrainPressureSystem _pressure;
        private TrainCrewCage _cage;
        private TrainArrivalTimer _timer;
        private RailroadGenerator _world;
        private PersecutorMonster _persecutor; // Server only.

        // Server: arrival/dwell sub-phases.
        private bool _entryClosing;
        private bool _arrivalSealed;
        private double _dockedSince;
        private ThrottleLever _lever;
        private bool _departRequested;
        private bool _cheatDepartPending; // Cheat: leave as soon as the station is ready, no lever and no dwell.
        private bool _cheatDepartArmed; // Cheat: depart requested while not docked; becomes pending on docking.
        private float _legStartOffset; // Train offset when the current leg began.
        private int _cheatSkipLegs; // Cheat: legs still to jump over.

        // All machines: what has already been applied to the gates.
        private int _appliedGateStation = -1;
        private StationSite _appliedGateSite;

        private void Awake()
        {
            _systems = RunSystems.Of(this);
            _timer = RunSystems.Find<TrainArrivalTimer>(this);
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            _phase.OnValueChanged += HandlePhaseChanged;
            _music.Bind(() => _phase.Value);
            _registry.Value.Register(this);

            if (IsServer)
            {
                if (_timer != null) _timer.Server_TakeScheduleControl();
                _subscriptions.Add(_registry.Value.Subscribe<ThrottleLever>(AttachLever, DetachLever));
            }

            if (_systems == null) return;
            _systems.BindTrain(train =>
            {
                if (!IsSpawned) return null;
                HandleTrainBound(train);
                return HandleTrainUnbound;
            });
        }

        // Everything below needs the train; _world stays null (and every tick idle) until it is here.
        private void HandleTrainBound(TrainAuthority train)
        {
            _train = train;
            _pressure = _systems.Pressure;
            _cage = _systems.CrewCage;

            _world = _train.Path != null ? _train.Path.Railroad : null;
            if (_world == null)
                Debug.LogError($"[{nameof(StationDirector)}] TrainPath has no RailroadGenerator — stations can't run.", this);

            // The session starts docked at the first station: the boiler doesn't burn until the train leaves the gate.
            if (IsServer && _phase.Value != StationPhase.Cruising && _pressure != null) _pressure.Server_SetStationHold(true);

            ApplyLocalState(snapGates: true);
        }

        // Idempotent: runs on train despawn and again on own despawn.
        private void HandleTrainUnbound()
        {
            if (_cage != null) _cage.SetLocked(false);
            _train = null;
            _pressure = null;
            _cage = null;
            _world = null;
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _despawnQueue.Clear();
            _blockages.Clear();
            _heldBy = null;
            _phase.OnValueChanged -= HandlePhaseChanged;
            _music.Unbind();
            foreach (IDisposable s in _subscriptions) s?.Dispose();
            _subscriptions.Clear();
            if (_registry.IsValueCreated) _registry.Value.Unregister(this);
            HandleTrainUnbound();
        }

        private void AttachLever(ThrottleLever lever)
        {
            DetachLever(_lever);
            _lever = lever;
            _lever.ServerDepartRequested += HandleDepartRequested;
            ServerApplyLeverGate(ready: false);
        }

        private void DetachLever(ThrottleLever lever)
        {
            if (lever == null || lever != _lever) return;
            _lever.ServerDepartRequested -= HandleDepartRequested;
            _lever = null;
        }

        // Only honored while docked and ready; ServerDocked consumes it on the same tick.
        private void HandleDepartRequested() => _departRequested = true;

        /// <summary>
        /// Server cheat: depart from the current station (or start the session at the first one) as soon as it is
        /// built and the train is stopped, skipping the lever hold and the dwell. When not docked, the request is
        /// remembered (repeats are no-ops) and fires on the next docking. False only off the server.
        /// </summary>
        public bool Server_CheatDepart()
        {
            if (!IsServer) return false;
            if (_phase.Value != StationPhase.Docked)
            {
                _cheatDepartArmed = true;
                return true;
            }
            // Skips the stoked-furnace rule of the first departure, so it must not leave on a cold boiler either.
            if (_pressure != null && !_pressure.HasBegunGameplay && _pressure.CurrentPressure < _pressure.MaxPressure)
                _pressure.Server_SetPressure(_pressure.MaxPressure);
            _cheatDepartPending = true;
            return true;
        }

        /// <summary>
        /// Server cheat: skip <paramref name="legs"/> legs. Docked: departs first. On each leg the train jumps to just
        /// short of the next entry gate, so arrival, verdict, gates and unloading run as normal.
        /// </summary>
        public bool Server_CheatSkipLegs(int legs, out string reason)
        {
            reason = null;
            if (!IsServer || legs < 1)
            {
                reason = "server only, legs >= 1.";
                return false;
            }
            if (_phase.Value == StationPhase.Arriving)
            {
                reason = "the train is arriving; wait for the dock.";
                return false;
            }
            _cheatSkipLegs = legs;
            if (_phase.Value == StationPhase.Docked) Server_CheatDepart();
            return true;
        }

        /// <summary>
        /// Server cheat, cruising only: moves the train along the leg by <paramref name="meters"/> (negative = back), or
        /// to <paramref name="legFraction"/> (0..1) of the leg when it is >= 0. Stays between the exit gate and the
        /// arrival trigger, so no phase is skipped or repeated.
        /// </summary>
        public bool Server_CheatWarp(float meters, float legFraction, out string reason)
        {
            reason = null;
            if (!IsServer || _phase.Value != StationPhase.Cruising)
            {
                reason = "only while cruising on a leg.";
                return false;
            }
            if (_train == null || !TryGetLegSpan(out float start, out float end))
            {
                reason = "the next station is not built yet.";
                return false;
            }
            float target = legFraction >= 0f ? Mathf.Lerp(start, end, legFraction) : _train.ServerPathOffset + meters;
            _train.Server_Teleport(ClampToBlockage(Mathf.Clamp(target, start, end), _train.ServerPathOffset));
            return true;
        }

        /// <summary>Root offsets a cruising train may be warped between: tail clear of the exit gate .. just short of the arrival trigger.</summary>
        private bool TryGetLegSpan(out float start, out float end)
        {
            start = end = 0f;
            if (!TryGetMarks(_station.Value + 1, out StationMarks next)) return false;
            start = _legStartOffset;
            end = Mathf.Max(start, next.EntryDoor - _noseOffset - ArrivalTriggerDistance() - CheatWarpMargin);
            return true;
        }

        private const float CheatWarpMargin = 5f;

        /// <summary>Docked and ready: unlocked in depart mode. Cruising: free. Otherwise locked.</summary>
        private void ServerApplyLeverGate(bool ready)
        {
            if (_lever == null) return;
            switch (_phase.Value)
            {
                case StationPhase.Cruising when _heldBy != null:
                    _lever.Server_SetGate(locked: true, departHoldSeconds: 0f, LeverLockReason.TrackBlocked);
                    break;
                case StationPhase.Cruising:
                    _lever.Server_SetGate(locked: false, departHoldSeconds: 0f);
                    break;
                case StationPhase.Docked when ready:
                    _lever.Server_SetGate(locked: false,
                        _station.Value == 0 ? _firstDepartHoldSeconds : _departHoldSeconds);
                    break;
                default:
                    _lever.Server_SetGate(locked: true, departHoldSeconds: 0f);
                    break;
            }
        }

        private void HandlePhaseChanged(StationPhase _, StationPhase current)
        {
            Debug.Log($"[{nameof(StationDirector)}] {current} — station {_station.Value}", this);
            _music.HandlePhase(current);
            OnPhaseChanged?.Invoke(current, _station.Value);
        }

        private void Update()
        {
            if (!IsSpawned) return;
            _music.Tick();
            if (IsServer && _despawnQueue.Count > 0) ServerDrainDespawns();
            ApplyLocalState(snapGates: false);
        }

        private void ApplyLocalState(bool snapGates)
        {
            if (_world != null)
            {
                // Release before building: a client several stations behind catches up link by link without piling up old world.
                _world.ReleaseThrough(_released.Value);
                _world.RequestBuiltThrough(_released.Value + 2);
            }

            if (_cage != null && _cage.IsLocked != _cageOn.Value)
                _cage.SetLocked(_cageOn.Value);

            ApplyGates(snapGates);
            ApplyStationParts();
        }

        /// <summary>
        /// Stations ahead are only their entry facade, stations behind only their exit facade; the current one is whole
        /// until its exit gate shuts behind the train. Runs on every machine from replicated state.
        /// </summary>
        private void ApplyStationParts()
        {
            if (_world == null) return;
            int s = _station.Value;
            for (int i = Mathf.Max(0, _released.Value + 1); i <= s + 2; i++)
            {
                StationSite site = _world.GetStation(i);
                if (site == null) continue;

                StationParts parts;
                if (i < s) parts = StationParts.ExitShell;
                else if (i > s) parts = StationParts.EntryShell;
                else if (_phase.Value == StationPhase.Cruising && (site.ExitGate == null || site.ExitGate.IsFullyClosed)) parts = StationParts.ExitShell;
                else parts = StationParts.All;
                site.RequireParts(parts);
                // Entry gate sealed and the leg behind released (station 0 never builds its rear facade).
                site.SetRearFacadeHidden(i == s && s >= 1 && _released.Value >= s - 1);
            }
        }

        private void ApplyGates(bool snap)
        {
            if (_world == null) return;
            StationSite site = _world.GetStation(_station.Value);
            if (site == null || !site.IsComplete) return;

            bool firstTime = _appliedGateSite != site || _appliedGateStation != _station.Value;
            _appliedGateSite = site;
            _appliedGateStation = _station.Value;

            var flags = (GateFlags)_gates.Value;
            bool entryOpen = (flags & GateFlags.EntryOpen) != 0;
            ApplyGate(site.EntryGate, entryOpen, (flags & GateFlags.EntrySealed) != 0, snap || (firstTime && !IsServer),
                entryOpen ? _entryGateOpenSeconds : -1f);
            bool exitOpen = (flags & GateFlags.ExitOpen) != 0;
            ApplyGate(site.ExitGate, exitOpen, (flags & GateFlags.ExitSealed) != 0, snap || (firstTime && !IsServer),
                exitOpen ? _exitGateOpenSeconds : -1f);
        }

        /// <summary>travelSeconds &lt; 0 = normal leaf travel.</summary>
        private static void ApplyGate(StationGate gate, bool open, bool sealedShut, bool snap, float travelSeconds)
        {
            if (gate == null) return;
            if (snap) gate.Snap(open);
            else if (travelSeconds > 0f) gate.SetOpen(open, travelSeconds);
            else gate.SetOpen(open);
            gate.SetSealed(sealedShut);
        }

        private void FixedUpdate()
        {
            if (!IsServer || !IsSpawned || _world == null) return;

            float offset = _train.ServerPathOffset;
            switch (_phase.Value)
            {
                case StationPhase.Docked: ServerDocked(offset); break;
                case StationPhase.Departing: ServerDeparting(offset); break;
                case StationPhase.Cruising: ServerCruising(offset); break;
                case StationPhase.Arriving: ServerArriving(offset); break;
            }

            ServerTickBlockages(_train.ServerPathOffset);
            ServerPublishLegProgress(offset);
            ServerTickPacing(Time.fixedDeltaTime);
        }

        /// <summary>
        /// Share of the leg covered: from where the tail cleared the exit gate to where arrival begins (nose
        /// _arrivalTriggerDistance short of the entry leaves). Published only when the percent changes.
        /// </summary>
        private void ServerPublishLegProgress(float offset)
        {
            byte value = _legProgress.Value;
            switch (_phase.Value)
            {
                case StationPhase.Docked:
                    value = _station.Value == 0 && !_train.HasBegunGameplay ? NoLegProgress : FullLegProgress;
                    _serverLegProgress = 1f;
                    break;
                case StationPhase.Departing:
                    value = 0;
                    _serverLegProgress = 0f;
                    break;
                case StationPhase.Cruising:
                    if (TryGetMarks(_station.Value + 1, out StationMarks next))
                    {
                        float end = next.EntryDoor - _noseOffset - _arrivalTriggerDistance;
                        float span = Mathf.Max(1f, end - _legStartOffset);
                        _serverLegProgress = Mathf.Clamp01((offset - _legStartOffset) / span);
                        value = (byte)Mathf.Clamp(Mathf.FloorToInt(_serverLegProgress * FullLegProgress), 0, FullLegProgress);
                    }
                    break;
                case StationPhase.Arriving:
                    value = FullLegProgress;
                    _serverLegProgress = 1f;
                    break;
            }

            if (_legProgress.Value != value) _legProgress.Value = value;
        }

        private void ServerDocked(float offset)
        {
            _train.Server_SetAutopilot(0f, offset, _decel);

            int k = _station.Value;
            StationSite here = _world.GetStation(k);
            bool ready = _world.IsBuiltThrough(k + 1)
                && here != null && here.HasParts(StationParts.All)
                && TryGetMarks(k, out _) && TryGetMarks(k + 1, out _)
                && _train.ServerSpeed <= 0.01f
                && (k == 0 || _cheatDepartPending || ServerNow() - _dockedSince >= _minDwellSeconds);

            ServerApplyLeverGate(ready);

            bool leverPushed = _departRequested || _cheatDepartPending;
            _departRequested = false;
            if (!ready) return;
            _cheatDepartPending = false;

            bool go = k == 0
                ? leverPushed || _train.HasBegunGameplay // dev AutoStartTrain begins gameplay without the lever
                : leverPushed || (_devLaunch != null && _devLaunch.StationAutoDepart);
            if (!go) return;

            if (k == 0 && !_train.HasBegunGameplay) ServerBeginSession();
            ServerBeginDeparture(k);
        }

        /// <summary>
        /// The lever hold at the first station starts the session (core gameplay). All BeginGameplay calls are idempotent.
        /// </summary>
        private void ServerBeginSession()
        {
            _train.BeginGameplay();
            if (_pressure != null) _pressure.BeginGameplay();
            if (_registry.Value.TryGetFirst(out TrainVoiceAudio voice)) voice.Server_TriggerHorn();
        }

        private void ServerBeginDeparture(int k)
        {
            // Dev auto paths skip the hold; the lever must still end up at MEDIUM or the train stops past the gate.
            if (_lever != null && _lever.Notch == ThrottleLever.StopNotch) _lever.Server_ForceNotch(ThrottleLever.MediumNotch);
            if (_pressure != null) _pressure.Server_SetStationHold(true);

            _cageOn.Value = true;
            _gates.Value = (byte)(k > 0 ? GateFlags.EntrySealed | GateFlags.ExitOpen : GateFlags.ExitOpen);
            _phase.Value = StationPhase.Departing;
            ServerApplyLeverGate(ready: false);
        }

        private void ServerDeparting(float offset)
        {
            int k = _station.Value;
            StationSite site = _world.GetStation(k);
            if (site == null || !TryGetMarks(k, out StationMarks marks)) return;

            float tail = offset + _tailOffset;
            // Leaves still moving: roll up to them, but never into a half-open opening.
            bool gateOpen = site.ExitGate == null || site.ExitGate.IsFullyOpen;
            float stop = gateOpen ? float.PositiveInfinity : marks.ExitDoor - _doorClearance - _noseOffset;
            _train.Server_SetAutopilot(_departSpeed, Mathf.Max(offset, stop), _decel);

            if (tail > marks.ExitDoor + _doorClearance) ServerCompleteDeparture(k, tail);
        }

        private void ServerCompleteDeparture(int k, float tail)
        {
            // Sealed the same tick the tail exits: no way back into the station.
            _gates.Value = (byte)((k > 0 ? GateFlags.EntrySealed : GateFlags.None) | GateFlags.ExitSealed);
            _cageOn.Value = false;

            _train.Server_ReleaseAutopilot();
            _legStartOffset = _train.ServerPathOffset;
            ServerBeginLegPacing();
            if (_pressure != null) _pressure.Server_SetStationHold(false);
            if (_timer != null) _timer.Server_StartLeg(ScheduleSecondsFor(k));
            ServerSpawnPersecutor(k, tail);

            _phase.Value = StationPhase.Cruising;
            ServerApplyLeverGate(ready: false);
        }

        private void ServerCruising(float offset)
        {
            int next = _station.Value + 1;
            if (!TryGetMarks(next, out StationMarks marks)) return;

            // The leg is counted off when the arrival begins, not here: the train is still cruising for a few ticks.
            if (_cheatSkipLegs > 0 && TryGetLegSpan(out _, out float skipTo) && offset < skipTo - 0.5f)
            {
                _train.Server_Teleport(skipTo);
                offset = _train.ServerPathOffset;
            }

            float nose = offset + _noseOffset;
            if (nose >= marks.EntryDoor - ArrivalTriggerDistance()) ServerBeginArrival(next);
        }

        /// <summary>
        /// As late as possible: just enough to brake from the current speed to approach speed and see the entry
        /// leaves open (plus a small margin), but never less than _arrivalTriggerDistance.
        /// </summary>
        private float ArrivalTriggerDistance() => ArrivalTriggerDistance(_train.ServerSpeed);

        private float ArrivalTriggerDistance(float speed)
        {
            float v = Mathf.Max(speed, _approachSpeed);
            float braking = (v * v - _approachSpeed * _approachSpeed) / (2f * _decel);
            float gateTravel = _approachSpeed * _entryGateOpenSeconds;
            return Mathf.Max(_arrivalTriggerDistance, braking + gateTravel + 8f);
        }

        private void ServerBeginArrival(int k)
        {
            _entryClosing = false;
            _arrivalSealed = false;
            if (_cheatSkipLegs > 0) _cheatSkipLegs--;

            if (_pressure != null) _pressure.Server_SetStationHold(true);
            if (_timer != null && _timer.State is ArrivalTimerState.Running or ArrivalTimerState.Paused) _timer.Server_CompleteLeg();
            if (_persecutor != null) _persecutor.Server_Frustrate();

            _station.Value = k;
            _gates.Value = (byte)GateFlags.EntryOpen;
            _cageOn.Value = true;
            _phase.Value = StationPhase.Arriving;

            // Always STOP on arrival, locked until docked, fully stopped and allowed to leave.
            if (_lever != null) _lever.Server_ForceNotch(ThrottleLever.StopNotch);
            ServerApplyLeverGate(ready: false);
        }

        private void ServerArriving(float offset)
        {
            int k = _station.Value;
            StationSite site = _world.GetStation(k);
            if (site == null || !TryGetMarks(k, out StationMarks marks)) return;

            float tail = offset + _tailOffset;
            float stop = marks.StopNose - _noseOffset;
            bool entryOpen = site.EntryGate == null || site.EntryGate.IsFullyOpen;
            if (!entryOpen && tail < marks.EntryDoor)
                stop = Mathf.Min(stop, marks.EntryDoor - _doorClearance - _noseOffset);

            bool inside = tail > marks.EntryDoor + _doorClearance;
            _train.Server_SetAutopilot(inside ? _platformSpeed : _approachSpeed, stop, _decel);

            if (!_entryClosing && inside)
            {
                // The seal is a solid collider across the whole opening: no way back out, leaves can keep moving.
                _entryClosing = true;
                _gates.Value = (byte)GateFlags.EntrySealed;
                _cageOn.Value = false;
            }

            if (_entryClosing && !_arrivalSealed && (site.EntryGate == null || site.EntryGate.IsFullyClosed))
            {
                _arrivalSealed = true;
                ServerSealBehind(k, marks);
            }

            bool stopped = offset >= stop - 0.05f && _train.ServerSpeed <= 0.01f;
            if (_arrivalSealed && stopped)
            {
                _dockedSince = ServerNow();
                _departRequested = false;
                _cheatDepartPending = _cheatSkipLegs > 0 || _cheatDepartArmed; // a multi-leg skip keeps rolling
                _cheatDepartArmed = false;
                _phase.Value = StationPhase.Docked;
            }
        }

        /// <summary>
        /// Entry gate fully closed: everything behind station k goes (world via _released on all machines,
        /// dropped items via server despawn), and so does the persecutor.
        /// </summary>
        private void ServerSealBehind(int k, StationMarks marks)
        {
            StationSite site = _world.GetStation(k);
            if (site != null) DespawnLooseItemsBehind(site.EntryDoorWorld, site.transform.forward);

            _released.Value = k - 1;
            ServerDespawnPersecutor();
            _cageOn.Value = false;
        }

        /// <summary>
        /// The train just left station k: the monster stands behind its rear facade (station k stays loaded
        /// until arrival at k+1) and lives for this leg.
        /// </summary>
        private void ServerSpawnPersecutor(int k, float tail)
        {
            ServerDespawnPersecutor();
            if (Server_PersecutorDisabled) return;
            if (!Server_LegHasPersecutor(k)) return;

            StationSite site = _world.GetStation(k);
            TrainPath path = _train.Path;
            if (site == null || path == null) return;

            var plan = new PersecutorLegPlan
            {
                Station = k,
                WallOffset = path.GetOffsetAtPosition(site.transform.position),
                RoofEndOffset = path.GetOffsetAtPosition(site.transform.TransformPoint(new Vector3(0f, 0f, site.Plan.Depth))),
                RoofHeight = site.Plan.FacadeHeight,
                GhostStart = tail,
                GhostMeters = LegMetersFor(k),
                ScheduleSeconds = ScheduleSecondsFor(k),
                // Route difficulty's share of the stop budget; 0 = the monster's own lag ladder.
                LagSeconds = Difficulty != null ? StopBudgetFor(k) * Difficulty.LagShare : 0f,
            };

            float start = plan.WallOffset - _persecutorPrefab.WallStandOff;
            Vector3 forward = path.GetRotation(start) * Vector3.forward;
            forward.y = 0f;
            PersecutorMonster monster = Instantiate(_persecutorPrefab, path.GetPosition(start),
                Quaternion.LookRotation(forward.sqrMagnitude > 0.0001f ? forward : Vector3.forward, Vector3.up));
            monster.Server_Prepare(plan);
            monster.NetworkObject.Spawn(destroyWithScene: true);
            _persecutor = monster;
        }

        /// <summary>Cheats (PersecutorCheats.Disabled): legs without a persecutor. Static, survives restarts.</summary>
        [NoAutoStaticsCleanup]
        public static bool Server_PersecutorDisabled { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Server_PersecutorDisabled = false;

        /// <summary>Server-only: the current leg's monster (null if none).</summary>
        public PersecutorMonster Server_Persecutor => _persecutor != null && _persecutor.IsSpawned ? _persecutor : null;

        /// <summary>Server-only (cheats): remove the current leg's monster.</summary>
        public void Server_DespawnPersecutor()
        {
            if (IsServer) ServerDespawnPersecutor();
        }

        private void ServerDespawnPersecutor()
        {
            if (_persecutor != null && _persecutor.IsSpawned) _persecutor.NetworkObject.Despawn(true);
            _persecutor = null;
        }

        /// <summary>Queues loose items behind the cut; ServerDrainDespawns removes a few per frame (no seal-frame hitch).</summary>
        private void DespawnLooseItemsBehind(Vector3 cutPoint, Vector3 forward)
        {
            int queued = 0;
            foreach (HeldItemBase item in FindObjectsByType<HeldItemBase>(FindObjectsInactive.Include))
            {
                if (!IsLooseBehind(item, cutPoint, forward)) continue;
                _despawnQueue.Enqueue((item, cutPoint, forward));
                queued++;
            }
            if (queued > 0)
                Debug.Log($"[{nameof(StationDirector)}] Despawning {queued} loose items left behind the station, {DespawnsPerFrame}/frame.");
        }

        private static bool IsLooseBehind(HeldItemBase item, Vector3 cutPoint, Vector3 forward)
        {
            if (item == null || !item.IsSpawned || item.IsHeld.Value) return false;
            if (item.TryGetComponent(out TrainRelativeSync sync) && sync.IsRelativeToTrain.Value) return false;
            return Vector3.Dot(item.transform.position - cutPoint, forward) < 0f;
        }

        private void ServerDrainDespawns()
        {
            for (int i = 0; i < DespawnsPerFrame && _despawnQueue.Count > 0; i++)
            {
                (HeldItemBase item, Vector3 cut, Vector3 forward) = _despawnQueue.Dequeue();
                // Re-checked: it may have been picked up or carried aboard since the seal.
                if (IsLooseBehind(item, cut, forward)) item.Server_RemoveFromWorld();
            }
        }

        /// <summary>Path offsets of the gates and stop point, computed once per station.</summary>
        private bool TryGetMarks(int index, out StationMarks marks)
        {
            if (_marks.TryGetValue(index, out marks)) return true;

            StationSite site = _world.GetStation(index);
            if (site == null || !site.IsComplete || !_world.TryGetStopPoint(index, out Vector3 stopPoint)) return false;

            TrainPath path = _train.Path;
            float entry = site.HasEntry ? path.GetOffsetAtPosition(site.EntryDoorWorld) : float.NaN;
            float exit = path.GetOffsetAtPosition(site.ExitDoorWorld);
            float stop = path.GetOffsetAtPosition(stopPoint);
            float portal = site.HasEntry ? path.GetOffsetAtPosition(site.PortalWorld) : float.NaN;
            marks = new StationMarks(portal, entry, exit, stop);
            _marks[index] = marks;

            // Old stations are never queried again; keeps the dictionary from growing forever.
            _marks.Remove(index - 3);
            return true;
        }

        /// <summary>Server: distance and schedule of the leg out of <paramref name="departedStation"/>; false until both ends are built.</summary>
        public bool Server_TryGetLegPlan(int departedStation, out float meters, out float scheduleSeconds)
        {
            meters = LegMetersFor(departedStation);
            scheduleSeconds = meters > 0f ? ScheduleSecondsFor(departedStation) : 0f;
            return meters > 0f;
        }

        /// <summary>Server: whether the persecutor will hunt the leg out of <paramref name="departedStation"/>.</summary>
        public bool Server_LegHasPersecutor(int departedStation) =>
            !Server_PersecutorDisabled && _persecutorPrefab != null && departedStation >= _persecutorPrefab.FirstStation
            && RulesFor(departedStation).Persecutor;

        /// <summary>
        /// Server, cruising: path meters the root still has to roll before the arrival autopilot takes over (the boiler is
        /// on hold from there). False off a leg or while the next station is not built.
        /// </summary>
        public bool Server_TryGetMetersToArrival(out float meters)
        {
            meters = 0f;
            if (!IsServer || _phase.Value != StationPhase.Cruising || !TryGetMarks(_station.Value + 1, out StationMarks next))
                return false;
            float arrivalRoot = next.EntryDoor - _noseOffset - ArrivalTriggerDistance();
            meters = Mathf.Max(0f, arrivalRoot - _train.ServerPathOffset);
            return true;
        }

        /// <summary>Server: path offset of the station's exit gate (where its leg begins); false until built.</summary>
        public bool Server_TryGetExitDoorOffset(int station, out float offset)
        {
            offset = 0f;
            if (!TryGetMarks(station, out StationMarks marks)) return false;
            offset = marks.ExitDoor;
            return true;
        }

        /// <summary>Train nose / tail from the root along the path, m (tail is negative).</summary>
        public float NoseOffset => _noseOffset;
        public float TailOffset => _tailOffset;

        /// <summary>Server: path offset of the train root once docked at the station; false until built.</summary>
        public bool Server_TryGetDockOffset(int station, out float offset)
        {
            offset = 0f;
            if (!TryGetMarks(station, out StationMarks marks)) return false;
            offset = marks.StopNose - _noseOffset;
            return true;
        }

        /// <summary>Server: path offset of the station's entry gate; false until built or for the first station.</summary>
        public bool Server_TryGetEntryDoorOffset(int station, out float offset)
        {
            offset = 0f;
            if (!TryGetMarks(station, out StationMarks marks) || float.IsNaN(marks.EntryDoor)) return false;
            offset = marks.EntryDoor;
            return true;
        }

        private float ScheduleSecondsFor(int departedStation)
        {
            float meters = LegMetersFor(departedStation);
            if (meters <= 0f) return 600f;
            // Route difficulty: drive time plus the leg's stop budget minus the lag share (RouteDifficultySO).
            RouteDifficultySO difficulty = Difficulty;
            float drive = meters / Mathf.Max(0.5f, _train.NominalSpeed);
            return difficulty != null ? drive + StopBudgetFor(departedStation) * (1f - difficulty.LagShare) : drive;
        }

        /// <summary>Dwell to dwell, meters. 0 if either station isn't built yet.</summary>
        private float LegMetersFor(int departedStation)
        {
            if (!TryGetMarks(departedStation, out StationMarks from) || !TryGetMarks(departedStation + 1, out StationMarks to))
                return 0f;
            return Mathf.Max(0f, to.StopNose - from.StopNose);
        }

        private double ServerNow() => GameClock.ServerNow(NetworkManager);

#if UNITY_EDITOR
        public void EditorSetup(DevLaunchSettingsSO devLaunch, float noseOffset, float tailOffset)
        {
            _devLaunch = devLaunch;
            _noseOffset = noseOffset;
            _tailOffset = tailOffset;
        }

        public void EditorSetPersecutor(PersecutorMonster prefab) => _persecutorPrefab = prefab;

        public void EditorSetLegRules(LegRulesSO rules) => _legRules = rules;
#endif
    }
}
