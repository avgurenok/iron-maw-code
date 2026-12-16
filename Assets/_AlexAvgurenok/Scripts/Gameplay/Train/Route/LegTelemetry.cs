using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Play statistics per leg, sent by every machine for its own player through IAnalyticsService (GameAnalytics).
    /// Everything comes from replicated state, so a client reports the same leg as the host. Every event carries
    /// custom dimension 01 = crew size (Solo/Duo/Trio/Quad), set when the leg starts. "LegNN" = leg from station NN.
    ///   Progression "LegNN": Start (left the station), Complete (score = seconds to the next arrival),
    ///     Fail (crew lost on this leg). Funnel/fail rate per leg comes from these.
    ///   Death:{Cold|Owl|Persecutor|Devoured|PulledIn|Knife|Injury}:{LegNN|StationNN}: this player died (own machine only).
    ///   CrewLost:{CrewLost|CarrierDevoured}:LegNN: the run ended on this leg.
    ///   Quit:{LegNN|StationNN}: the player left the run (menu, closed tab, host gone) before it ended.
    ///   FuelTotal:LegNN (value = fuel units this player threw in on the leg), Fuel:LegNN:{category} per throw (station loading counts for the leg starting there).
    ///   Money:LegNN (value = money the altar issued the crew at the station that ended leg NN).
    ///   Condition:{key}:LegNN (value = paid rerolls): the leg condition the leg departed under.
    ///   Pacing (value = leg progress 0..100 when it happened, so GameAnalytics shows where on the leg):
    ///     DeathAt:LegNN (this player died), CrewLostAt:LegNN (run ended), PersecutorClose:LegNN (first time the monster
    ///     is within CloseMeters of the loco tail), PersecutorHug:LegNN (first hug), FinalApproach:LegNN (value =
    ///     monster distance in m at the phase start, -1 = no monster).
    ///   Legacy: LegN:Seconds, LegN:Stops, LegN:StoppedSeconds, LegN:RescueCrate, Session:FirstDepartSeconds.
    /// </summary>
    public class LegTelemetry : MonoBehaviour, IRuntimable
    {
        [Tooltip("A standstill this long while cruising counts as a stop.")]
        [SerializeField, Min(0.5f)] private float _stopSeconds = 2f;
        [SerializeField, Min(0f)] private float _stoppedSpeed = 0.2f;
        [Tooltip("PersecutorClose fires the first time the monster is this near the loco tail on a leg, m.")]
        [SerializeField, Min(0f)] private float _closeMeters = 150f;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly List<IDisposable> _subscriptions = new();
        private StationDirector _stations;
        private RunSystems _systems;
        private TrainAuthority Train => _systems != null ? _systems.Train : null; // Null until the train spawns here.
        private GameRestartRelay _relay;

        private float _spawnedAt;
        private bool _firstDepartReported;
        private bool _runEnded;
        private bool _everDeparted;
        private int _leg = -1;
        private float _legStartedAt;
        private int _stops;
        private float _stoppedSince = -1f;
        private float _stoppedTotal;
        private bool _stopCounted;
        private float _legFuel;
        private int _moneyLeg = -1;
        private int _moneyAtLegStart;
        private bool _closeReported;
        private bool _hugReported;
        private bool _finalReported;

        private void Awake()
        {
            _systems = RunSystems.Of(this);
            _stations = RunSystems.Find<StationDirector>(this);
        }

        private void OnEnable()
        {
            _registry.Value.Register(this);
            _stations.OnPhaseChanged += HandlePhaseChanged;
            _subscriptions.Add(_registry.Value.Subscribe<PlayerHealth>(h => h.OnDied += HandleDied, h => h.OnDied -= HandleDied));
            _subscriptions.Add(_registry.Value.Subscribe<GameRestartRelay>(AttachRelay, DetachRelay));
            _spawnedAt = Time.time;
        }

        private void OnDisable()
        {
            ReportQuitIfRunning();
            _stations.OnPhaseChanged -= HandlePhaseChanged;
            foreach (IDisposable sub in _subscriptions) sub.Dispose();
            _subscriptions.Clear();
            DetachRelay(_relay);
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
        }

        private void OnApplicationQuit() => ReportQuitIfRunning();

        /// <summary>The dead-end crate dropped on the current leg (RescueCoalDrop, every machine).</summary>
        public void ReportRescueCrate() => Track(a => a.TrackDesign($"Leg{_stations.StationIndex}:RescueCrate"));

        /// <summary>This machine's player threw fuel into the furnace (FurnaceInteractable, owner side).</summary>
        public void ReportLocalFuel(FuelCategory category, float fuel)
        {
            if (fuel <= 0f) return;
            // Fuel loaded at a station belongs to the leg that starts there.
            _legFuel += fuel;
            string place = LegStage(_leg >= 0 ? _leg : _stations.StationIndex);
            Track(a => a.TrackDesign($"Fuel:{place}:{category}", fuel));
        }

        private void AttachRelay(GameRestartRelay relay)
        {
            DetachRelay(_relay);
            _relay = relay;
            _relay.RunEndRequested += HandleRunEnd;
        }

        private void DetachRelay(GameRestartRelay relay)
        {
            if (relay == null || relay != _relay) return;
            _relay.RunEndRequested -= HandleRunEnd;
            _relay = null;
        }

        private void HandleRunEnd(CrewLossCause cause, int incident)
        {
            if (_runEnded) return;
            _runEnded = true;
            int leg = _leg >= 0 ? _leg : _stations.StationIndex;
            bool onLeg = _leg >= 0;
            float progress = ProgressPercent();
            float fuel = _legFuel;
            float seconds = _leg >= 0 ? Time.time - _legStartedAt : 0f;
            _leg = -1;
            Track(a =>
            {
                a.TrackProgression(AnalyticsProgressionStatus.Fail, Mathf.RoundToInt(seconds), LegStage(leg));
                a.TrackDesign($"CrewLost:{cause}:{LegStage(leg)}");
                if (onLeg) a.TrackDesign($"CrewLostAt:{LegStage(leg)}", progress);
                a.TrackDesign($"FuelTotal:{LegStage(leg)}", fuel);
            });
        }

        private void HandleDied(PlayerHealth health)
        {
            if (!health.IsOwner) return;
            string cause = CauseTag(health.DeathCause);
            if (cause == null) return;
            string place = PlaceTag();
            bool onLeg = _leg >= 0;
            float progress = ProgressPercent();
            Track(a =>
            {
                a.TrackDesign($"Death:{cause}:{place}");
                if (onLeg) a.TrackDesign($"DeathAt:{place}", progress);
            });
        }

        private void ReportQuitIfRunning()
        {
            if (_runEnded || !_everDeparted) return;
            _runEnded = true;
            string place = PlaceTag();
            Track(a => a.TrackDesign($"Quit:{place}"));
        }

        private void HandlePhaseChanged(StationPhase phase, int station)
        {
            switch (phase)
            {
                case StationPhase.Departing when !_firstDepartReported:
                    _firstDepartReported = true;
                    float wait = Time.time - _spawnedAt;
                    Track(a => a.TrackDesign("Session:FirstDepartSeconds", wait));
                    break;
                case StationPhase.Cruising:
                    ReportMoney(station);
                    _everDeparted = true;
                    _leg = station;
                    _legStartedAt = Time.time;
                    _stops = 0;
                    _closeReported = _hugReported = _finalReported = false;
                    _stoppedTotal = 0f;
                    _stoppedSince = -1f;
                    int crew = CountCrew();
                    LegConditionDirector conditions = RunSystems.Find<LegConditionDirector>(this);
                    LegConditionSO condition = conditions != null ? conditions.Current : null;
                    int rerolls = conditions != null ? conditions.Rerolls : 0;
                    Track(a =>
                    {
                        a.SetCrewSize(crew);
                        a.TrackProgression(AnalyticsProgressionStatus.Start, LegStage(station));
                        // Leg condition in force and how many paid rerolls it took (value).
                        if (condition != null) a.TrackDesign($"Condition:{condition.Key}:{LegStage(station)}", rerolls);
                    });
                    break;
                case StationPhase.Arriving when _leg >= 0 && station == _leg + 1:
                    int leg = _leg;
                    float seconds = Time.time - _legStartedAt;
                    int stops = _stops;
                    float stopped = _stoppedTotal + (_stoppedSince >= 0f ? Time.time - _stoppedSince : 0f);
                    float fuel = _legFuel;
                    _legFuel = 0f;
                    _leg = -1;
                    Track(a =>
                    {
                        a.TrackProgression(AnalyticsProgressionStatus.Complete, Mathf.RoundToInt(seconds), LegStage(leg));
                        a.TrackDesign($"FuelTotal:{LegStage(leg)}", fuel);
                        a.TrackDesign($"Leg{leg}:Seconds", seconds);
                        a.TrackDesign($"Leg{leg}:Stops", stops);
                        a.TrackDesign($"Leg{leg}:StoppedSeconds", stopped);
                    });
                    break;
            }
        }

        // Remnants found on leg N are sold at station N+1, so leg N's money are counted until the train leaves it.
        private void ReportMoney(int station)
        {
            if (!_registry.Value.TryGetFirst(out MoneyWallet wallet)) return;
            int issued = wallet.IssuedTotal;
            if (_moneyLeg >= 0 && station == _moneyLeg + 1)
            {
                int earned = issued - _moneyAtLegStart;
                string stage = LegStage(_moneyLeg);
                Track(a => a.TrackDesign($"Money:{stage}", earned));
            }
            _moneyLeg = station;
            _moneyAtLegStart = issued;
        }

        private int CountCrew()
        {
            int count = 0;
            foreach (PlayerHealth _ in _registry.Value.GetAll<PlayerHealth>()) count++;
            return Mathf.Max(1, count);
        }

        private void Update()
        {
            if (_leg < 0 || Train == null || _stations.Phase != StationPhase.Cruising) return;
            TickPacingEvents();

            bool stopped = Mathf.Abs(Train.SyncSpeed.Value) <= _stoppedSpeed;
            if (!stopped)
            {
                if (_stoppedSince >= 0f) _stoppedTotal += Time.time - _stoppedSince;
                _stoppedSince = -1f;
                _stopCounted = false;
                return;
            }

            if (_stoppedSince < 0f) _stoppedSince = Time.time;
            if (!_stopCounted && Time.time - _stoppedSince >= _stopSeconds)
            {
                _stopCounted = true;
                _stops++;
            }
        }

        /// <summary>Monster contact and the final approach, once per leg, from replicated state.</summary>
        private void TickPacingEvents()
        {
            if (_closeReported && _hugReported && _finalReported) return;
            _registry.Value.TryGetFirst(out PersecutorMonster monster);
            bool live = monster != null && monster.IsSpawned && monster.HasPlan;
            float distance = live ? Train.CurrentPathOffset - monster.PathOffset - monster.HugBehindTrain : -1f;
            string stage = LegStage(_leg);

            if (!_finalReported && _stations.PacingPhase == LegPacingPhase.FinalApproach)
            {
                _finalReported = true;
                float at = live ? Mathf.Max(0f, distance) : -1f;
                Track(a => a.TrackDesign($"FinalApproach:{stage}", at));
            }
            if (!live) return;
            if (!_hugReported && monster.State == PersecutorState.Hug)
            {
                _hugReported = true;
                float progress = ProgressPercent();
                Track(a => a.TrackDesign($"PersecutorHug:{stage}", progress));
            }
            bool chasing = monster.State is PersecutorState.Pursue or PersecutorState.Ponder or PersecutorState.Surge
                or PersecutorState.Hug or PersecutorState.Winded;
            if (!_closeReported && chasing && distance <= _closeMeters)
            {
                _closeReported = true;
                float progress = ProgressPercent();
                Track(a => a.TrackDesign($"PersecutorClose:{stage}", progress));
            }
        }

        private float ProgressPercent() => _stations.TryGetLegProgress(out float progress) ? Mathf.Round(progress * 100f) : -1f;

        private string PlaceTag() => _leg >= 0 ? LegStage(_leg) : $"Station{_stations.StationIndex:00}";

        private static string LegStage(int leg) => $"Leg{leg:00}";

        private static string CauseTag(PlayerDeathCause cause) => cause switch
        {
            PlayerDeathCause.HeatLoss => "Cold",
            PlayerDeathCause.Owl => "Owl",
            PlayerDeathCause.MeatDogs => "MeatDogs",
            PlayerDeathCause.VoidHorizon => "Persecutor",
            PlayerDeathCause.TrainDevoured => "Devoured",
            PlayerDeathCause.GameOverPull => "PulledIn",
            PlayerDeathCause.Knife => "Knife",
            PlayerDeathCause.Damage => "Injury",
            _ => null, // Debug/None: not real play
        };

        private static void Track(Action<IAnalyticsService> send)
        {
            if (ServiceLocator.TryResolve(out IAnalyticsService analytics)) send(analytics);
        }
    }
}
