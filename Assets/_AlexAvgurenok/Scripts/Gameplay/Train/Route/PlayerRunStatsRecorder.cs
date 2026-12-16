using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Feeds the local player's statistics (IPlayerStatsService) from the Game scene. Every machine records its own
    /// profile from replicated state only (traveled distance, station index), so a client counts the same run as the
    /// host. One locomotive = one run, but nothing is recorded until the train has fully left its station (the
    /// Cruising phase): a contributor who only sits in the lobby, boards or never pulls the lever leaves no trace
    /// in the profile, no run, no day, no money. The run counts from the moment the departure began, so a late
    /// joiner (who boards while the train is docked) is credited from the station it left. A day is one full departure
    /// (day 1 at the first; arriving at the next station adds nothing, leaving it completely is day 2). It ends when the
    /// locomotive despawns: a restart, leaving to the menu, a lost connection. The game-over screen should call
    /// EndRun() so a defeat closes the run at once.
    /// </summary>
    public class PlayerRunStatsRecorder : NetworkBehaviour
    {
        [Tooltip("Seconds between distance reports; every phase change also reports and saves.")]
        [SerializeField, Min(0.25f)] private float _reportSeconds = 1f;

        private StationDirector _stations;
        private MoneyWallet _wallet;
        private RunSystems _systems;
        private float _lastMeters; // Last distance seen: the train may be gone when the run closes.
        private IPlayerStatsService _stats;
        private IShiftReportService _shift;
        private IRunTracker _run;
        private float _shiftBaseMeters;
        private int _shiftBaseMoney;
        private bool _hasBaseline;
        private float _baseMeters;
        private int _departures;
        private int _baseMoney;
        private float _nextReport;
        private ISovereignWallet _sovereigns;
        private int _sovereignDollarsSeen;

        private void Awake()
        {
            _systems = RunSystems.Of(this);
            _stations = RunSystems.Find<StationDirector>(this);
            _wallet = RunSystems.Find<MoneyWallet>(this);
        }

        public override void OnNetworkSpawn()
        {
            // A new locomotive is a new run: the previous shift's facts must not leak into its report.
            if (ServiceLocator.TryResolve(out _shift)) _shift.ResetShift();
            else Debug.LogError($"[{nameof(PlayerRunStatsRecorder)}] IShiftReportService is not registered: the shift report will be empty.");
            LinkSovereigns();

            if (!ServiceLocator.TryResolve(out _stats))
            {
                Debug.LogError($"[{nameof(PlayerRunStatsRecorder)}] IPlayerStatsService is not registered: this run is not recorded.");
                return;
            }

            _hasBaseline = false;
            _stations.OnPhaseChanged += HandlePhaseChanged;
            // Already under way when this machine spawns the train (a reconnect): record from here.
            if (_stations.Phase == StationPhase.Cruising) StartRun();
        }

        public override void OnNetworkDespawn()
        {
            UnlinkSovereigns();
            EndRun();
        }

        public override void OnDestroy()
        {
            UnlinkSovereigns();
            EndRun();
            base.OnDestroy();
        }

        /// <summary>Closes the run now (game over). The next locomotive begins a new one.</summary>
        public void EndRun()
        {
            if (_stations != null) _stations.OnPhaseChanged -= HandlePhaseChanged;
            if (_run == null) return;
            _run.Report(Meters, _departures, checkpoint: false);
            _run.ReportMoney(IssuedMoney);
            TrackShift();
            _run.End();
            _run = null;
        }

        private void Update()
        {
            if (_run == null || Time.unscaledTime < _nextReport) return;
            _nextReport = Time.unscaledTime + _reportSeconds;
            _run.Report(Meters, _departures);
            _run.ReportMoney(IssuedMoney);
            TrackShift();
        }

        private void TrackShift() => _shift?.TrackShift(Mathf.Max(0f, Meters - _shiftBaseMeters), _departures,
            Mathf.Max(0, IssuedMoney - _shiftBaseMoney), _stations.StationIndex);

        private float Meters => _systems != null && _systems.Train != null ? _lastMeters = _systems.Train.TraveledDistance : _lastMeters;

        private int IssuedMoney => _wallet != null ? _wallet.IssuedTotal : 0;

        // A new day: the arrival at a station (and every other phase) is a safe moment to save.
        private void HandlePhaseChanged(StationPhase phase, int station)
        {
            if (_run != null)
            {
                if (phase == StationPhase.Cruising) _departures++;
                _run.Report(Meters, _departures, checkpoint: true);
                return;
            }

            // Waiting for the departure: remember where it began, start the run once the train is fully out.
            if (phase == StationPhase.Departing && !_hasBaseline)
            {
                _hasBaseline = true;
                _baseMeters = Meters;
                _baseMoney = IssuedMoney;
            }
            else if (phase == StationPhase.Cruising)
            {
                StartRun();
            }
        }

        // ─── Sovereigns ────────────────────────────────────────────────────────
        // Every machine credits its own account with the altar income it witnesses: the server-written cumulative
        // MoneyWallet.SovereignDollars, from the value this machine spawned with (a late joiner gets nothing from before).
        // Independent of the stats run: a joiner docked at a station is credited before its first departure.

        private void LinkSovereigns()
        {
            if (_wallet == null) return;
            if (!ServiceLocator.TryResolve(out _sovereigns))
            {
                Debug.LogError($"[{nameof(PlayerRunStatsRecorder)}] ISovereignWallet is not registered: no Sovereigns this run.");
                return;
            }
            _sovereignDollarsSeen = _wallet.SovereignDollars;
            _wallet.SovereignDollarsChanged -= HandleSovereignDollars;
            _wallet.SovereignDollarsChanged += HandleSovereignDollars;
        }

        private void UnlinkSovereigns()
        {
            if (_wallet != null) _wallet.SovereignDollarsChanged -= HandleSovereignDollars;
        }

        private void HandleSovereignDollars(int previous, int current)
        {
            int delta = current - _sovereignDollarsSeen;
            if (delta <= 0) return; // the server never lowers it
            _sovereignDollarsSeen = current;
            long minted = _sovereigns.CreditDollars(delta, $"altar income at station {_stations.StationIndex}");
            if (minted > 0) _shift?.AddSovereigns((int)Math.Min(minted, int.MaxValue));
        }

        private void StartRun()
        {
            if (_run != null || _stats == null) return;
            _shiftBaseMeters = _hasBaseline ? _baseMeters : Meters;
            _shiftBaseMoney = _hasBaseline ? _baseMoney : IssuedMoney;
            // Read before BeginRun: it adds this run to the record at once.
            _shift?.BeginShift(_stations.StationIndex, _stats.Current.BestRunMeters);
            _run = _hasBaseline
                ? _stats.BeginRun(_baseMeters, _baseMoney)
                : _stats.BeginRun(Meters, IssuedMoney);
            _hasBaseline = false;
            _departures = 1;
            _run.Report(Meters, _departures, checkpoint: true);
        }
    }
}
