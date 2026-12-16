using Avgurenok.Gameplay;
using System;
using System.Globalization;

namespace Avgurenok.UI
{
    /// <summary>Localized twins of the PlayerStatsSnapshot.Format* helpers (API cannot reach Loc).</summary>
    public static class StatsText
    {
        /// <summary>"12.3 KM": one decimal, invariant culture.</summary>
        public static string Km(double meters) =>
            Loc.F("{0} KM", (Math.Floor(meters / 100.0) / 10.0).ToString("0.0", CultureInfo.InvariantCulture));

        /// <summary>"$12": whole dollars.</summary>
        public static string Money(double money) =>
            "$" + ((long)Math.Floor(money)).ToString(CultureInfo.InvariantCulture);

        public static string MoneyPerDay(double perDay) => Loc.F("{0} PER DAY", Money(perDay));

        public static string Shifts(long shifts)
        {
            string count = shifts.ToString(CultureInfo.InvariantCulture);
            return shifts == 1 ? Loc.F("{0} SHIFT", count) : Loc.F("{0} SHIFTS", count);
        }

        public static string Days(int days) =>
            days == 1 ? Loc.T("1 DAY") : Loc.F("{0} DAYS", days.ToString(CultureInfo.InvariantCulture));
    }
}
