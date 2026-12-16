using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>Plain Persistent-side holder for the open shift's facts and the pending report (see IShiftReportService).</summary>
    public sealed class ShiftReportService : IShiftReportService
    {
        private float _startedAt;
        private ShiftReport _pending;

        public bool HasShift { get; private set; }
        public int Sovereigns { get; private set; }
        public double Meters { get; private set; }
        public int Days { get; private set; }
        public int Money { get; private set; }
        public int Repository { get; private set; }
        public double BestMetersBefore { get; private set; }
        public double Seconds => HasShift ? Time.realtimeSinceStartup - _startedAt : 0.0;

        public void ResetShift()
        {
            ClearFigures();
            Sovereigns = 0;
        }

        // Everything but the Sovereigns: those may arrive before the shift begins (a joiner docked at a station).
        private void ClearFigures()
        {
            HasShift = false;
            Meters = 0.0;
            Days = 0;
            Money = 0;
            Repository = 0;
            BestMetersBefore = 0.0;
        }

        public void BeginShift(int startRepository, double bestMetersBefore)
        {
            ClearFigures();
            HasShift = true;
            BestMetersBefore = bestMetersBefore;
            Repository = startRepository;
            _startedAt = Time.realtimeSinceStartup;
        }

        public void TrackShift(double meters, int days, int money, int repository)
        {
            if (!HasShift) return;
            Meters = meters;
            Days = days;
            Money = money;
            Repository = repository;
        }

        public void AddSovereigns(int sovereigns)
        {
            if (sovereigns > 0) Sovereigns += sovereigns;
        }

        public void Post(ShiftReport report) => _pending = report;

        public bool TryTake(out ShiftReport report)
        {
            report = _pending;
            _pending = null;
            return report != null;
        }
    }
}
