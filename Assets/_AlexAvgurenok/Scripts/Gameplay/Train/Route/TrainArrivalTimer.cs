using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Arrival timer: time left until the scheduled arrival at the next station. Host-authoritative and hidden since
    /// 2026-11-20 (the cab screen shows PersecutorRangeDisplay); the day report prints its actual leg time.
    ///
    /// Leg lifecycle:
    ///   Idle --Server_StartLeg(sec)--> Running <--> Paused
    ///                                     |
    ///                         Server_CompleteLeg()
    ///                                     v
    ///                                 Finished --Server_StartLeg--> Running ...
    /// Running keeps going past zero: RemainingSeconds goes negative, which means late.
    ///
    /// Economy contract: Server_CompleteLeg() returns and publishes an ArrivalVerdict. Station economy multiplies
    /// the resource payout by verdict.ResourceMultiplier: early -> 1 + bonus (proportional to time saved, capped),
    /// within the on-time window (±_onTimeGraceSeconds) -> exactly 1, late -> 1 - penalty (proportional, capped).
    /// The formula lives HERE, server-only; clients receive the finished multiplier and never recompute it from
    /// their copies of the inspector fields. PreviewVerdict() = "what you'd get arriving right now".
    ///
    /// Sync: time is server time; only the start moment, accumulated time and state are networked, not ticking
    /// seconds — no per-frame traffic, and late joiners see correct numbers. OnLegFinished fires on server AND clients.
    /// </summary>
    public class TrainArrivalTimer : NetworkBehaviour, IRuntimable
    {
        // Server-authoritative tuning — never read these on a client.

        [Header("Placeholder Schedule (until stations exist)")]
        [Tooltip("Start a leg automatically when the train first moves (BeginGameplay).")]
        [SerializeField] private bool _autoStartOnGameplayBegin = true;
        [Tooltip("Auto-leg duration, seconds.")]
        [SerializeField, Min(1f)] private float _autoLegSeconds = 600f;

        [Header("On Time Window")]
        [Tooltip("± seconds around the scheduled time that count as 'on time' (multiplier exactly 1).")]
        [SerializeField, Min(0f)] private float _onTimeGraceSeconds = 5f;

        [Header("Early Bonus")]
        [Tooltip("Bonus per unit fraction of time saved. 1 = arriving 20% early -> +20% payout.")]
        [SerializeField, Min(0f)] private float _earlyBonusPerFraction = 1f;
        [Tooltip("Bonus cap (0.5 = at most +50%).")]
        [SerializeField, Min(0f)] private float _maxEarlyBonus = 0.5f;

        [Header("Late Penalty")]
        [Tooltip("Penalty per unit fraction of lateness. 1 = 20% of the schedule late -> -20%.")]
        [SerializeField, Min(0f)] private float _latePenaltyPerFraction = 1f;
        [Tooltip("Penalty cap (1 = lateness can reduce the payout to zero).")]
        [SerializeField, Range(0f, 1f)] private float _maxLatePenalty = 1f;

        private readonly NetworkVariable<ArrivalTimerState> _state = new(
            ArrivalTimerState.Idle, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<float> _scheduledSeconds = new(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // Server time at which the CURRENT running stretch began (reset on every Resume).
        private readonly NetworkVariable<double> _runningSince = new(
            0d, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // Leg time accumulated before the current stretch (pauses don't add to it).
        private readonly NetworkVariable<float> _accumulatedSeconds = new(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<ArrivalVerdict> _lastVerdict = new(
            default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        public ArrivalTimerState State => _state.Value;

        /// <summary>Scheduled duration of the current (or last) leg, seconds.</summary>
        public float ScheduledSeconds => _scheduledSeconds.Value;

        /// <summary>Elapsed leg time, seconds. Frozen at arrival in Finished.</summary>
        public float ElapsedSeconds => _state.Value == ArrivalTimerState.Running
            ? _accumulatedSeconds.Value + (float)Math.Max(0d, ServerNow() - _runningSince.Value)
            : _accumulatedSeconds.Value;

        /// <summary>Seconds until scheduled arrival. Negative means late.</summary>
        public float RemainingSeconds => _scheduledSeconds.Value - ElapsedSeconds;

        public bool IsOverdue => (_state.Value is ArrivalTimerState.Running or ArrivalTimerState.Paused)
                                 && RemainingSeconds < 0f;

        /// <summary>Verdict of the last completed leg. LegIndex 0 = no legs yet.</summary>
        public ArrivalVerdict LastVerdict => _lastVerdict.Value;

        /// <summary>Fires on server and all clients when a leg is closed by Server_CompleteLeg().</summary>
        public event Action<ArrivalVerdict> OnLegFinished;

        /// <summary>Fires on server and all clients on state change.</summary>
        public event Action<ArrivalTimerState> OnStateChanged;

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private RunSystems _systems;
        private TrainAuthority Train => _systems != null ? _systems.Train : null; // Null until the train spawns here.
        private bool _autoStarted;
        private int _legCounter;
        private bool _externalSchedule;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            _state.OnValueChanged += HandleStateChanged;
            _lastVerdict.OnValueChanged += HandleVerdictChanged;

            if (IsServer)
            {
                _systems = RunSystems.Of(this);
                _legCounter = _lastVerdict.Value.LegIndex;
            }

            _registry.Value.Register(this);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();

            _state.OnValueChanged -= HandleStateChanged;
            _lastVerdict.OnValueChanged -= HandleVerdictChanged;

            if (_registry.IsValueCreated)
                _registry.Value.Unregister(this);
        }

        private void Update()
        {
            if (!IsServer || !IsSpawned) return;

            // Placeholder schedule until stations take over: the leg starts with the train's first move.
            if (!_externalSchedule && _autoStartOnGameplayBegin && !_autoStarted && Train != null && Train.HasBegunGameplay)
            {
                _autoStarted = true;
                if (_state.Value == ArrivalTimerState.Idle) Server_StartLeg(_autoLegSeconds);
            }
        }

        /// <summary>
        /// Server-only: StationDirector drives the schedule from now on (leg starts on departure, closes on the
        /// next arrival); the auto-start and route-end placeholders go quiet. Idempotent.
        /// </summary>
        public void Server_TakeScheduleControl()
        {
            if (!IsServer) return;
            _externalSchedule = true;
        }

        /// <summary>
        /// Server-only: starts a new leg of scheduledSeconds. Works from any state; an unclosed leg is
        /// discarded without a verdict.
        /// </summary>
        public void Server_StartLeg(float scheduledSeconds)
        {
            if (!IsServer) return;

            _scheduledSeconds.Value = Mathf.Max(1f, scheduledSeconds);
            _accumulatedSeconds.Value = 0f;
            _runningSince.Value = ServerNow();
            _state.Value = ArrivalTimerState.Running;
        }

        /// <summary>Server-only: freezes the countdown (cutscene, loading, dwell outside a leg).</summary>
        public void Server_Pause()
        {
            if (!IsServer || _state.Value != ArrivalTimerState.Running) return;

            _accumulatedSeconds.Value = ElapsedSeconds;
            _state.Value = ArrivalTimerState.Paused;
        }

        public void Server_Resume()
        {
            if (!IsServer || _state.Value != ArrivalTimerState.Paused) return;

            _runningSince.Value = ServerNow();
            _state.Value = ArrivalTimerState.Running;
        }

        /// <summary>
        /// Server-only: the train arrived. Freezes time, computes the payout multiplier, publishes the verdict and
        /// returns it to the caller (station economy). Outside a leg returns default (LegIndex 0) — callers must check.
        /// </summary>
        public ArrivalVerdict Server_CompleteLeg()
        {
            if (!IsServer) return default;
            if (_state.Value is not (ArrivalTimerState.Running or ArrivalTimerState.Paused)) return default;

            float actual = ElapsedSeconds;
            _accumulatedSeconds.Value = actual;

            ArrivalVerdict verdict = BuildVerdict(++_legCounter, _scheduledSeconds.Value, actual);
            _state.Value = ArrivalTimerState.Finished;
            _lastVerdict.Value = verdict;
            return verdict;
        }

        /// <summary>Server-only: reset to Idle without a verdict (session restart, route cancel).</summary>
        public void Server_Cancel()
        {
            if (!IsServer) return;

            _accumulatedSeconds.Value = 0f;
            _scheduledSeconds.Value = 0f;
            _state.Value = ArrivalTimerState.Idle;
        }

        /// <summary>
        /// Server-only: the verdict arriving right now would produce; changes nothing.
        /// Returns default on clients, since the formula tuning is server-side.
        /// </summary>
        public ArrivalVerdict PreviewVerdict()
        {
            if (!IsServer || _state.Value is not (ArrivalTimerState.Running or ArrivalTimerState.Paused))
                return default;

            return BuildVerdict(_legCounter + 1, _scheduledSeconds.Value, ElapsedSeconds);
        }

        private ArrivalVerdict BuildVerdict(int legIndex, float scheduled, float actual)
        {
            float delta = actual - scheduled; // Negative = early.
            float multiplier = 1f;

            if (delta < -_onTimeGraceSeconds)
            {
                float earlyFraction = (-delta - _onTimeGraceSeconds) / scheduled;
                multiplier = 1f + Mathf.Min(_maxEarlyBonus, earlyFraction * _earlyBonusPerFraction);
            }
            else if (delta > _onTimeGraceSeconds)
            {
                float lateFraction = (delta - _onTimeGraceSeconds) / scheduled;
                multiplier = 1f - Mathf.Min(_maxLatePenalty, lateFraction * _latePenaltyPerFraction);
            }

            return new ArrivalVerdict(legIndex, scheduled, actual, Mathf.Max(0f, multiplier));
        }

        private void HandleStateChanged(ArrivalTimerState _, ArrivalTimerState current) =>
            OnStateChanged?.Invoke(current);

        // LegIndex grows every leg, so two numerically identical arrivals still raise two events.
        private void HandleVerdictChanged(ArrivalVerdict _, ArrivalVerdict current) =>
            OnLegFinished?.Invoke(current);

        private double ServerNow() => GameClock.ServerNow(NetworkManager);
    }

    public enum ArrivalTimerState : byte { Idle, Running, Paused, Finished }

    /// <summary>
    /// Leg result read by the station economy when resources are handed in.
    /// The multiplier is computed by the server; clients only display it.
    /// </summary>
    [Serializable]
    public struct ArrivalVerdict : INetworkSerializeByMemcpy, IEquatable<ArrivalVerdict>
    {
        /// <summary>1-based leg number; 0 = no verdict.</summary>
        public int LegIndex;
        public float ScheduledSeconds;
        public float ActualSeconds;
        /// <summary>Resource payout multiplier: &gt;1 bonus, 1 on time, &lt;1 penalty, always &gt;= 0.</summary>
        public float ResourceMultiplier;

        public ArrivalVerdict(int legIndex, float scheduledSeconds, float actualSeconds, float resourceMultiplier)
        {
            LegIndex = legIndex;
            ScheduledSeconds = scheduledSeconds;
            ActualSeconds = actualSeconds;
            ResourceMultiplier = resourceMultiplier;
        }

        public bool IsValid => LegIndex > 0;

        /// <summary>Actual minus scheduled, seconds; negative = arrived early.</summary>
        public float DeltaSeconds => ActualSeconds - ScheduledSeconds;

        public bool IsEarly => ResourceMultiplier > 1f;
        public bool IsLate => ResourceMultiplier < 1f;

        public bool Equals(ArrivalVerdict other) =>
            LegIndex == other.LegIndex && ScheduledSeconds.Equals(other.ScheduledSeconds)
            && ActualSeconds.Equals(other.ActualSeconds) && ResourceMultiplier.Equals(other.ResourceMultiplier);

        public override bool Equals(object obj) => obj is ArrivalVerdict other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(LegIndex, ScheduledSeconds, ActualSeconds, ResourceMultiplier);
    }
}
