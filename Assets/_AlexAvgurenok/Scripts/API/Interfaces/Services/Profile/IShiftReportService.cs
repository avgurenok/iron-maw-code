namespace Avgurenok.API
{
    /// <summary>
    /// Keeps the facts of the current shift (run) outside the Game scene, so they survive the locomotive being
    /// devoured, and carries the finished report across the scene change into the main menu.
    /// </summary>
    public interface IShiftReportService : IService
    {
        /// <summary>A new locomotive appeared: the previous shift's facts are dropped.</summary>
        void ResetShift();

        /// <summary>The run began counting (first full departure). Keeps the Sovereigns already earned this run.
        /// <paramref name="bestMetersBefore"/> is this machine's longest-distance record before the run, for the NEW RECORD line.</summary>
        void BeginShift(int startRepository, double bestMetersBefore);

        /// <summary>Longest-distance record when the shift began (0 when none).</summary>
        double BestMetersBefore { get; }

        /// <summary>Progress of the open shift, relative to its start.</summary>
        void TrackShift(double meters, int days, int money, int repository);

        bool HasShift { get; }
        /// <summary>Sovereigns this machine's account earned since the locomotive spawned (reset by ResetShift only).</summary>
        int Sovereigns { get; }
        void AddSovereigns(int sovereigns);
        double Meters { get; }
        int Days { get; }
        int Money { get; }
        int Repository { get; }
        /// <summary>Real seconds since the shift began.</summary>
        double Seconds { get; }

        /// <summary>The report waits here until the main menu shows it.</summary>
        void Post(ShiftReport report);
        bool TryTake(out ShiftReport report);
    }
}
