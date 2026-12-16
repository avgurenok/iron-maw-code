using Cysharp.Threading.Tasks;
using System;
using System.Globalization;
using System.Threading;

namespace Avgurenok.API
{
    /// <summary>The contributor's career numbers, as printed on the card. Distances in meters.</summary>
    public readonly struct PlayerStatsSnapshot
    {
        public double TotalMeters { get; }
        public long Runs { get; }
        public double BestRunMeters { get; }
        public int LongestShiftDays { get; }
        /// <summary>Days worked over every run together.</summary>
        public long TotalDays { get; }
        /// <summary>Money issued for Remnants over every run together.</summary>
        public long TotalMoney { get; }
        /// <summary>Most money the crew was issued during one run this contributor was aboard for.</summary>
        public long BestShiftMoney { get; }

        /// <summary>
        /// The public number shown to the whole crew (card stamp "MAX", lobby, loading screen): the longest distance
        /// of one run in whole meters. The crew's distance: a late joiner is credited the whole run.
        /// </summary>
        public int PublicBestMeters => (int)Math.Min(Math.Floor(BestRunMeters), int.MaxValue);

        /// <summary>Money issued per day worked.</summary>
        public double MoneyPerDay => TotalDays > 0 ? (double)TotalMoney / TotalDays : 0.0;

        /// <summary>Mean distance of one run, the run in progress included.</summary>
        public double AverageRunMeters => Runs > 0 ? TotalMeters / Runs : 0.0;

        public PlayerStatsSnapshot(double totalMeters, long runs, double bestRunMeters, int longestShiftDays, long totalDays, long totalMoney, long bestShiftMoney)
        {
            TotalMeters = totalMeters;
            Runs = runs;
            BestRunMeters = bestRunMeters;
            LongestShiftDays = longestShiftDays;
            TotalDays = totalDays;
            TotalMoney = totalMoney;
            BestShiftMoney = bestShiftMoney;
        }

        /// <summary>"12.3 KM": one decimal, invariant culture, no upper limit on the integer part.</summary>
        public static string FormatKm(double meters) =>
            (Math.Floor(meters / 100.0) / 10.0).ToString("0.0", CultureInfo.InvariantCulture) + " KM";

        /// <summary>"$12": whole dollars.</summary>
        public static string FormatMoney(double money) =>
            "$" + ((long)Math.Floor(money)).ToString(CultureInfo.InvariantCulture);

        public static string FormatMoneyPerDay(double perDay) => FormatMoney(perDay) + " PER DAY";

        public static string FormatShifts(long shifts) =>
            shifts.ToString(CultureInfo.InvariantCulture) + (shifts == 1 ? " SHIFT" : " SHIFTS");

        public static string FormatDays(int days) => days == 1 ? "1 DAY" : days.ToString(CultureInfo.InvariantCulture) + " DAYS";
    }

    /// <summary>One run (from the locomotive's arrival in the world until it is gone). Feed it from the game runtime.</summary>
    public interface IRunTracker
    {
        bool IsActive { get; }

        /// <summary>
        /// Current state of the run. <paramref name="traveledMeters"/> is the locomotive's monotonic traveled distance;
        /// <paramref name="daysReached"/> is the day count of this run: one per full departure from a station, so the
        /// first departure is day 1, arriving at the next station adds nothing, leaving it completely is day 2.
        /// Cheap: call it often. <paramref name="checkpoint"/> forces the store to disk (and a cloud sync when due).
        /// </summary>
        void Report(float traveledMeters, int daysReached, bool checkpoint = false);

        /// <summary>The crew wallet counter of issued money (monotonic per run). Only growth since the run began counts.</summary>
        void ReportMoney(int issuedTotal);

        /// <summary>Closes the run for good. Safe to call twice.</summary>
        void End();
    }

    /// <summary>
    /// The player's statistics: sealed in PlayerPrefs for a local record, in Cloud Save for an account. Anything the game
    /// cannot read back (edited, copied from another record, rolled back) falls to zero.
    /// </summary>
    public interface IPlayerStatsService : IService
    {
        PlayerStatsSnapshot Current { get; }

        /// <summary>The numbers changed (also when the record was swapped by a sign-in or sign-out).</summary>
        event Action Changed;

        /// <summary>
        /// A new run starts: the run counter goes up at once, so a run closed by a crash still counts.
        /// <paramref name="startMeters"/> / <paramref name="startMoney"/> are the locomotive's values at that moment
        /// (a late joiner gets credit only for what it rode and the crew issued while it was aboard; the longest-distance
        /// record alone takes the locomotive's whole traveled distance, the crew's). Ends a run still open.
        /// </summary>
        IRunTracker BeginRun(float startMeters, int startMoney = 0);

        /// <summary>
        /// Wipes the statistics back to a first-day zero: this record, and for an account also its Cloud Save copy.
        /// Name, hair color and the account itself are not touched. Throws during a run, while a sync is running,
        /// or when the cloud is unreachable (then nothing is changed). The Sovereign wallet (balance, bought items) survives
        /// unless <paramref name="keepWallet"/> is false (dev full wipe; the cloud copy is overwritten, so the union merge
        /// cannot bring the items back from it; another device's cached record still can).
        /// </summary>
        UniTask ResetAsync(bool keepWallet = true, CancellationToken ct = default);
    }

    /// <summary>The account flow's side of the statistics (kept apart so gameplay code never sees it).</summary>
    public interface IPlayerStatsAccountLink : IService
    {
        /// <summary>
        /// Switches to the account's record: the unsynced local record is folded into it, then it is merged with Cloud Save.
        /// Throws when the cloud is unreachable; the folded record stays on this device and syncs later.
        /// </summary>
        UniTask EnterAccountAsync(CancellationToken ct = default);

        /// <summary>Merges the account record with Cloud Save (no-op for a local record). Throws on failure.</summary>
        UniTask SyncAsync(CancellationToken ct = default);

        /// <summary>Back to a fresh local record; the account record stays in the cloud and in this device's cache.</summary>
        void LeaveAccount();
    }
}
