namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The payout-rate formula (user 2026-11-27), pure and stateless. Every deathless leg banks a gain for the whole run:
    /// leg i of the current streak gains min(first + step * (i - 1), cap): 10, 15, 20, 25, 25 ...
    /// A death never takes banked percent away: that leg gains nothing and the next streak starts again at the first gain.
    /// The sum (banked + requisition bonus) is clamped by the settings (never below 0 %).
    /// </summary>
    public static class RemnantRateRules
    {
        /// <summary>Gain of leg <paramref name="streak"/> of a streak (1 = first deathless leg), %.</summary>
        public static int LegGain(EconomySettingsSO settings, int streak)
        {
            if (streak <= 0) return 0;
            long gain = settings.StreakFirstLegPercent + (long)settings.StreakStepPercent * (streak - 1);
            return (int)System.Math.Min(gain, System.Math.Min(settings.StreakLegCapPercent, settings.MaxRatePercent));
        }

        /// <summary>Banked percent of one unbroken streak of <paramref name="legs"/> legs (tests, reports).</summary>
        public static int StreakSum(EconomySettingsSO settings, int legs)
        {
            long sum = 0;
            for (int i = 1; i <= legs; i++) sum += LegGain(settings, i);
            return (int)System.Math.Min(sum, settings.MaxRatePercent);
        }

        public static int Percent(EconomySettingsSO settings, int banked, int permanent = 0) =>
            System.Math.Clamp(banked + permanent, settings.MinRatePercent, settings.MaxRatePercent);

        /// <summary>Every term of a station's rate, for the fax sheets.</summary>
        /// <param name="streak">Deathless legs in a row after this arrival (0 = broken).</param>
        /// <param name="gain">Percent this arrival banked (0 when the leg lost someone).</param>
        /// <param name="banked">Banked streak percent after this arrival, gain included.</param>
        /// <param name="permanent">Requisition bonus, %: kept for the run.</param>
        public static RateBreakdown Breakdown(EconomySettingsSO settings, int streak, int gain, int banked, int permanent = 0) =>
            new RateBreakdown(streak, gain, banked, Percent(settings, banked, permanent));
    }

    /// <summary>The payout-rate terms of one station, all in percent.</summary>
    public readonly struct RateBreakdown
    {
        /// <summary>Deathless legs in a row (0 = the streak broke on this leg).</summary>
        public readonly int Streak;
        /// <summary>Percent this leg added to the bank.</summary>
        public readonly int Gain;
        /// <summary>All banked streak percent so far (this leg included); deaths never lower it.</summary>
        public readonly int StreakPercent;
        public readonly int Total;

        public RateBreakdown(int streak, int gain, int streakPercent, int total)
        {
            Streak = streak;
            Gain = gain;
            StreakPercent = streakPercent;
            Total = total;
        }
    }
}
