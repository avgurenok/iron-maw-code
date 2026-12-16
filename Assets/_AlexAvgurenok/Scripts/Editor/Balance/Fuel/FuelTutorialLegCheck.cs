using System.Collections.Generic;
using System.Linq;
using System.Text;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Fuel Catalog section for the tutorial leg: does the free coal at station 0 pass the lever gate, does the train
    /// then run dry on the way (the forced stop the leg teaches), does the authored loot cover the gap with spare, and
    /// does a full clear stay below the S1 harpoon price. Uses the same range formula as the dead-end crate (BoilerRange).
    /// </summary>
    public static class FuelTutorialLegCheck
    {
        private const string RulesPath = "Assets/_AlexAvgurenok/Settings/Route/LegRules.asset";
        private const string ShopPath = "Assets/_AlexAvgurenok/Settings/Economy/StationShopSettings.asset";
        private const string EconomyPath = "Assets/_AlexAvgurenok/Settings/Economy/EconomySettings.asset";

        /// <summary>Remnant payout at S1 if the crew arrives on time with a clean leg (streak +15, timetable +40).</summary>
        private const float BestS1RateMultiplier = 1.55f;

        public static void Append(StringBuilder sb, List<string> issues, IReadOnlyList<FuelItemRow> rows, in FuelMathInputs train,
            in FuelAssumptions a)
        {
            var rules = AssetDatabase.LoadAssetAtPath<LegRulesSO>(RulesPath);
            var shop = AssetDatabase.LoadAssetAtPath<StationShopSettingsSO>(ShopPath);
            if (rules == null || shop == null)
            {
                sb.AppendLine("## Tutorial leg (S0 -> S1)");
                sb.AppendLine();
                sb.AppendLine("LegRules.asset or StationShopSettings.asset missing: run IRON MAW/Route/Setup Leg Rules.");
                sb.AppendLine();
                return;
            }

            LegProfile leg = rules.For(0);
            float drain = FuelLegEstimator.Profile(train, train.MediumThrottle, train.NominalPressure).Drain;
            float speed = train.NominalSpeed, nominal = train.NominalPressure;

            float startBox = shop.StartCoalSmall * Pressure(rows, shop.CoalSmall) + shop.StartCoalBig * Pressure(rows, shop.CoalBig);
            float gate = rules.FirstDeparturePressure;
            float cruise = Mathf.Max(0f, train.Legs.TutorialMeters - a.StationOverheadMeters);
            float rangeOnBox = BoilerRange.Meters(startBox, drain, speed, nominal);
            float needed = BoilerRange.PressureFor(cruise, drain, speed, nominal);
            // Fed on the move, the gap is needed - startBox. A crew that ran dry restarts from a dead fire, and crawling
            // at low pressure costs more per meter: that is the amount the heap at the stop point must cover.
            float feedOnMove = Mathf.Max(0f, needed - startBox);
            float deficit = BoilerRange.PressureFor(Mathf.Max(0f, cruise - rangeOnBox), drain, speed, nominal);

            float lootFuel = 0f, lootRemnantFuel = 0f;
            int money = 0, lumps = 0;
            foreach (LegLootEntry e in leg.Loot ?? System.Array.Empty<LegLootEntry>())
            {
                if (e?.Prefab == null) continue;
                FuelItemRow row = RowOf(rows, e.Prefab);
                float value = row != null ? MaxFeed(row) : FuelRules.PressureOf(e.Prefab);
                FuelCategory category = row != null ? row.Category : e.Prefab.FuelCategory;
                if (category.IsRealFuel()) { lootFuel += value * e.Count; lumps += e.Count; }
                if (e.Prefab is Remnant remnant) { money += remnant.Money * e.Count; lootRemnantFuel += value * e.Count; }
            }

            int harpoon = shop.GetPedestal(ShopCategory.Harpoon)?.Price ?? 0;
            int startBalance = AssetDatabase.LoadAssetAtPath<EconomySettingsSO>(EconomyPath)?.StartingBalance ?? 0;
            float bestBalance = startBalance + money * BestS1RateMultiplier;

            sb.AppendLine("## Tutorial leg (S0 -> S1)");
            sb.AppendLine();
            sb.AppendLine($"Rules: Persecutor {On(leg.Persecutor)}, Owl {On(leg.Owl)}, Hunter {On(leg.Hunter)}, MeatDogs {On(leg.MeatDogs)}, " +
                          $"dead-end crate {On(leg.RescueCrate)} (-{rules.RescueFineMoney} money).");
            sb.AppendLine();
            sb.AppendLine("| Check | Value |");
            sb.AppendLine("|---|---|");
            sb.AppendLine($"| Free coal at S0 | {FuelCatalog.F(startBox)} pressure ({shop.StartCoalSmall} small + {shop.StartCoalBig} big) |");
            sb.AppendLine($"| Lever gate (first departure) | {FuelCatalog.F(gate)} |");
            sb.AppendLine($"| Cruise to cover | {FuelCatalog.F(cruise)} m ({FuelCatalog.F(train.Legs.TutorialMeters)} m leg - {FuelCatalog.F(a.StationOverheadMeters)} m station overhead) |");
            sb.AppendLine($"| Runs dry after | {FuelCatalog.F(rangeOnBox)} m on the free coal (MEDIUM, slowing below {FuelCatalog.F(nominal)}) |");
            sb.AppendLine($"| Pressure for the whole cruise | {FuelCatalog.F(needed)} (fed on the move: {FuelCatalog.F(feedOnMove)} more) |");
            sb.AppendLine($"| After running dry | {FuelCatalog.F(deficit)} pressure to finish from a dead fire (the deficit) |");
            sb.AppendLine($"| Authored real fuel on the leg | {FuelCatalog.F(lootFuel)} ({lumps} pieces, x{FuelCatalog.F(deficit > 0f ? lootFuel / deficit : 0f)} the deficit) |");
            sb.AppendLine($"| Remnants on the leg | {money} money base, {FuelCatalog.F(lootRemnantFuel)} pressure if burned |");
            sb.AppendLine($"| Best balance at S1 | {FuelCatalog.F(bestBalance)} (start {startBalance} + Remnants x{FuelCatalog.F(BestS1RateMultiplier)}) vs harpoon {harpoon} |");
            sb.AppendLine();

            if (startBox + 0.5f < gate) issues.Add($"Tutorial: the free coal at S0 ({FuelCatalog.F(startBox)}) can't pass the lever gate ({FuelCatalog.F(gate)}).");
            if (rangeOnBox >= cruise) issues.Add($"Tutorial: the free coal carries the train the whole leg ({FuelCatalog.F(rangeOnBox)} of {FuelCatalog.F(cruise)} m): no forced stop.");
            if (deficit > 0f && lootFuel > deficit * 4f) issues.Add($"Tutorial: authored fuel ({FuelCatalog.F(lootFuel)}) is over 4x the deficit ({FuelCatalog.F(deficit)}): a full clear carries a large boiler into leg 1.");
            if (deficit > 0f && lootFuel < deficit * 1.2f) issues.Add($"Tutorial: authored fuel ({FuelCatalog.F(lootFuel)}) covers less than 1.2x the deficit ({FuelCatalog.F(deficit)}).");
            if (harpoon > 0 && bestBalance >= harpoon) issues.Add($"Tutorial: a full clear affords the harpoon at S1 ({FuelCatalog.F(bestBalance)} >= {harpoon}).");
        }

        private static float Pressure(IReadOnlyList<FuelItemRow> rows, HeldItemBase prefab)
        {
            if (prefab == null) return 0f;
            FuelItemRow row = RowOf(rows, prefab);
            return row != null ? MaxFeed(row) : FuelRules.PressureOf(prefab);
        }

        private static float MaxFeed(FuelItemRow row) => FuelCatalog.MaxFeed(row);

        private static FuelItemRow RowOf(IReadOnlyList<FuelItemRow> rows, Object prefab)
        {
            string path = AssetDatabase.GetAssetPath(prefab);
            return rows.FirstOrDefault(r => r.Path == path);
        }

        private static string On(bool value) => value ? "on" : "off";
    }
}
