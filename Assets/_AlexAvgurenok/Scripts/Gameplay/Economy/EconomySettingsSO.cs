using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Currency data: names, starting balance and cap of the crew's money. No logic beyond formatting;
    /// MoneyWallet applies it, AltarIntake pays into it.
    /// </summary>
    [CreateAssetMenu(fileName = "EconomySettings", menuName = "IRON MAW/Economy/Economy Settings")]
    public class EconomySettingsSO : ScriptableObject
    {
        [Header("Wallet")]
        [Tooltip("Crew balance at the start of a run.")]
        [SerializeField, Min(0)] private int _startingBalance;
        [Tooltip("Hard cap. The altar counter has a sign drum and 5 digit drums, so 99 999 is the most it can show.")]
        [SerializeField, Min(1)] private int _maxBalance = 99_999;
        [Tooltip("Deepest debt. Death debts may take the balance below zero, down to this.")]
        [SerializeField, Range(-99_999, 0)] private int _minBalance = -99_999;

        [Header("Death debt")]
        [Tooltip("Money charged for any crew death on leg 0. The balance may go negative; the fine is final.")]
        [SerializeField, Min(0)] private int _deathDebtBase = 100;
        [Tooltip("Each further leg raises the death debt by this share of the base, %: 100, 150, 200 ...")]
        [SerializeField, Min(0)] private int _deathDebtLegStepPercent = 50;

        [Header("Payout rate")]
        [Tooltip("Lowest Remnant payout coefficient, %. Never negative: a lost streak is punishment enough (user 2026-11-21).")]
        [SerializeField, Range(0, 100)] private int _minRatePercent;
        [Tooltip("Highest coefficient, %. The altar screen shows 3 digits, so 999 at most.")]
        [SerializeField, Range(0, 999)] private int _maxRatePercent = 999;

        [Header("Rate rules (RemnantRateRules)")]
        [Tooltip("Rate gain of the first deathless leg of a streak, %. Gains are banked for the run; a death only stops them.")]
        [SerializeField, Min(0)] private int _streakFirstLegPercent = 10;
        [Tooltip("Each further deathless leg in a row gains this much more than the previous one, %: 10, 15, 20 ...")]
        [SerializeField, Min(0)] private int _streakStepPercent = 5;
        [Tooltip("Largest gain of one deathless leg, %: 10, 15, 20, 25, 25 ...")]
        [SerializeField, Min(0)] private int _streakLegCapPercent = 25;

        public int StreakFirstLegPercent => _streakFirstLegPercent;
        public int StreakStepPercent => _streakStepPercent;
        public int StreakLegCapPercent => _streakLegCapPercent;

        public int MinRatePercent => Mathf.Max(0, _minRatePercent);
        public int MaxRatePercent => _maxRatePercent;

        public int StartingBalance => Mathf.Min(_startingBalance, _maxBalance);
        public int MaxBalance => _maxBalance;
        public int MinBalance => Mathf.Min(0, _minBalance);

        /// <summary>Money one crew death costs on <paramref name="leg"/> (0 = the tutorial leg).</summary>
        public int DeathDebt(int leg) =>
            (int)System.Math.Min(int.MaxValue, (long)_deathDebtBase * (100L + (long)_deathDebtLegStepPercent * System.Math.Max(0, leg)) / 100L);

        /// <summary>"$12", "-$5".</summary>
        public string FormatAmount(int amount) => MoneyText.Format(amount);
    }
}
