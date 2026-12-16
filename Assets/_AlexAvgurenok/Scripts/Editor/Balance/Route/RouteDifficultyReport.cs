using System.Globalization;
using System.IO;
using System.Text;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Per-leg table of the route difficulty (RouteDifficultySO) next to the pre-2026-11-21 system, written to
    /// Docs/Balance/RouteDifficulty.md. Pure formulas, no Play Mode: lengths without jitter, the train at nominal speed,
    /// fuel at MEDIUM (MediumPressurePerKm, see the Fuel Catalog). Run after every change to the asset.
    /// </summary>
    public static class RouteDifficultyReport
    {
        public const string ReportPath = "Docs/Balance/RouteDifficulty.md";
        private const string MENU = "IRON MAW/Balance/Route Difficulty Report";
        private const string AssetPath = "Assets/_AlexAvgurenok/Settings/Route/RouteDifficulty.asset";
        private const int Legs = 30;

        // Train and economy facts the report assumes (Locomotive.prefab, Fuel Catalog, StationShopSettings).
        private const float TrainSpeed = 8.5f;
        private const float BoostSpeed = 13.6f;
        private const float MediumPressurePerKm = 60f;
        private const float CoalSmallPressure = 16f;
        private const int CoalDispenserBase = 70;
        private const int HarpoonPrice = 1800;

        // Lethal Company average scrap per looting day since the run start, quotas 1..12 (the reference the user gave,
        // decompiled quota formula): the curve the per-km pressure is compared with. One leg ~ one LC day.
        private static readonly int[] LcPerDay = { 43, 61, 81, 104, 132, 164, 203, 250, 304, 369, 443, 530 };

        // The system before the route difficulty: Game.unity _legs, StationDirector 0.55 / 150 s, Persecutor lag ladder.
        private const float OldFirstMeters = 2400f, OldGrowthMeters = 920f, OldMaxMeters = 11200f;
        private const float OldSpeedFraction = 0.55f, OldBufferSeconds = 150f;
        private const float OldLagFirst = 160f, OldLagStep = 40f, OldLagMin = 20f;

        [MenuItem(MENU)]
        private static void Menu()
        {
            string report = Write();
            Debug.Log($"[{nameof(RouteDifficultyReport)}] Written to {ReportPath}.\n{report}");
        }

        /// <summary>Builds the report from the asset, writes it to ReportPath and returns it.</summary>
        public static string Write()
        {
            var d = AssetDatabase.LoadAssetAtPath<RouteDifficultySO>(AssetPath);
            if (d == null) return $"No RouteDifficultySO at {AssetPath}.";

            CultureInfo c = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine("# Route difficulty by leg");
            sb.AppendLine();
            sb.AppendLine($"Generated from `{AssetPath}` by {nameof(RouteDifficultyReport)} ({MENU}). Leg 0 (tutorial) is never touched.");
            sb.AppendLine("Stop budget = seconds the crew may stand still over the whole leg before the monster's schedule reaches");
            sb.AppendLine("the train (LegPacing then makes early stops cheaper than late ones). Fuel at MEDIUM without stops.");
            sb.AppendLine();
            sb.AppendLine("## Time, Persecutor, fuel (old -> new)");
            sb.AppendLine();
            sb.AppendLine("| Leg | Tier | Length km | Drive min | Stop budget s | Budget s/km | Monster pace m/s | Final chase m/s | Fuel pressure | CoalSmall | Pressure x leg 1 (LC x) |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|");
            float firstPerKm = d.StopBudgetSeconds(1) / (d.LegMeters(1) / 1000f);
            for (int leg = 1; leg <= Legs; leg++)
            {
                float oldM = Mathf.Min(OldMaxMeters, OldFirstMeters + OldGrowthMeters * (leg - 1));
                float oldSchedule = oldM / (TrainSpeed * OldSpeedFraction) + OldBufferSeconds;
                float oldLag = Mathf.Max(OldLagMin, OldLagFirst - OldLagStep * (leg - 1));
                float oldBudget = oldSchedule - oldM / TrainSpeed + oldLag;
                float oldFuel = oldM / 1000f * MediumPressurePerKm;

                float m = d.LegMeters(leg);
                float schedule = d.ScheduleSeconds(leg, m, TrainSpeed);
                float budget = d.StopBudgetSeconds(leg);
                float fuel = m / 1000f * MediumPressurePerKm * d.BoilerDrain(leg);

                sb.AppendLine(string.Format(c,
                    "| {0} | {1} | {2:0.0} -> {3:0.0} | {4:0.0} -> {5:0.0} | {6:0} -> {7:0} | {8:0} -> {9:0} | {10:0.0} -> {11:0.0} | 10 -> {12:0.0} | {13:0} -> {14:0} | {15:0.0} -> {16:0.0} | {17:0.00} ({18}) |",
                    leg, Tier(leg), oldM / 1000f, m / 1000f, oldM / TrainSpeed / 60f, m / TrainSpeed / 60f,
                    oldBudget, budget, oldBudget / (oldM / 1000f), budget / (m / 1000f),
                    oldM / oldSchedule, m / schedule, d.FinalChaseSpeed(leg),
                    oldFuel, fuel, oldFuel / CoalSmallPressure, fuel / CoalSmallPressure,
                    firstPerKm / (budget / (m / 1000f)),
                    leg <= LcPerDay.Length ? (LcPerDay[leg - 1] / (float)LcPerDay[0]).ToString("0.00", c) : "-"));
            }

            sb.AppendLine();
            sb.AppendLine("## Cold, economy, threats, landmarks (new; old = x1 / +0 everywhere)");
            sb.AppendLine();
            sb.AppendLine("| Leg | Heat loss | Prices (station = leg + 1) | Coal dispenser (flat, not inflated) | Harpoon | Risky loot | Owl threshold | Owl +attacks | Hunter min tension | Hunter ramp step | Dog spacing | Dogs per herd | Frost +fields | Landmark max cut | Landmark +m |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
            for (int leg = 1; leg <= Legs; leg++)
            {
                int station = leg + 1;
                sb.AppendLine(string.Format(c,
                    "| {0} | x{1:0.00} | x{2:0.00} | {3} | {4} | x{5:0.00} | x{6:0.00} | +{7} | {8:0.00} | {9:0.00} | x{10:0.00} | {11:+0;-0;0} | +{12} | -{13} | +{14:0} |",
                    leg, d.HeatLoss(leg), d.PriceInflation(station), CoalDispenserBase, d.Inflate(HarpoonPrice, station),
                    d.RiskyLoot(leg), d.OwlThreshold(leg), d.OwlExtraAttacks(leg), d.HunterMinTension(leg), d.HunterRampStepSpeed(leg),
                    d.DogHerdSpacing(leg), d.DogHerdSizeDelta(leg), d.FrostFieldBonus(leg),
                    d.LandmarkMaxCut(leg), d.LandmarkExtraDistance(leg)));
            }

            sb.AppendLine();
            sb.AppendLine($"Train cruise {TrainSpeed} m/s, boost {BoostSpeed} m/s: the final chase must stay below the boost.");
            sb.AppendLine("Every lever is capped (the boiler drain too: x1.3 max); the coal dispenser price is flat (not route-inflated).");
            sb.AppendLine("Tiers are design targets (LC-style): easy = new crews pass, medium = new crews start dying,");
            sb.AppendLine("hard = an average crew usually ends here, hardcore = strong crews and records.");

            string report = sb.ToString();
            string full = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ReportPath));
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, report);
            return report;
        }

        private static string Tier(int leg) => leg <= 3 ? "easy" : leg <= 6 ? "medium" : leg <= 9 ? "hard" : "hardcore";
    }
}
