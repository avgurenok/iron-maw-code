using System.Text;
using Avgurenok.API;
using Avgurenok.Gameplay;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>Leg conditions: put a condition on the board (works mid-leg too), free reroll, a starfall now, status. Host only.</summary>
    public class ConditionCheats : CheatModule
    {
        public override string Title => "Condition";

        private static bool TryDirector(out LegConditionDirector director)
        {
            director = null;
            return ServiceLocator.TryResolve(out IRuntimeRegistry registry) && registry.TryGetFirst(out director);
        }

        /// <summary>Sets condition <paramref name="key"/> (cheat name, e.g. whiteout) on the board.</summary>
        public string Set(string key)
        {
            if (!Gate(nameof(Set))) return null;
            if (!TryDirector(out LegConditionDirector d) || d.Settings == null) return "no condition director/settings";
            int index = d.Settings.IndexOf(key);
            if (index < 0) return $"unknown condition '{key}' ({Keys(d)})";
            return d.Server_Set(index) ? $"condition {d.Current.Key} (locked {d.IsLocked})" : "refused";
        }

        /// <summary>Free reroll from the shuffle bag (no wallet, no lock check).</summary>
        public string Reroll()
        {
            if (!Gate(nameof(Reroll))) return null;
            if (!TryDirector(out LegConditionDirector d)) return "no condition director";
            return d.Server_Reroll() ? $"rerolled to {d.Current.Key} ({d.Rerolls} rerolls, next ${d.RerollPrice})" : "nothing to reroll to";
        }

        public string Starfall()
        {
            if (!Gate(nameof(Starfall))) return null;
            if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry) || !registry.TryGetFirst(out StarfallDirector starfall))
                return "no starfall director";
            return starfall.Server_LaunchNow() ? $"falling ({starfall.Count} this leg)" : "no valid landing spot in sight";
        }

        public override string Status()
        {
            if (!TryDirector(out LegConditionDirector d)) return "no condition director";
            var sb = new StringBuilder();
            LegConditionState s = d.State;
            sb.Append($"station {s.Station}: {(d.Current != null ? d.Current.Key : "-")}, rerolls {s.Rerolls}, next ${d.RerollPrice}, locked {s.Locked}");
            sb.Append($"\nin force: {(LegConditions.InForce(ServiceLocator.Resolve<IRuntimeRegistry>()) is { } c ? c.Key : "normal")}");
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry))
            {
                if (registry.TryGetFirst(out LegConditionEnvironment env))
                    sb.Append($"\nenv weight {env.Weight:F2}, tint {env.ItemTintActive}, breathing {env.BreathingPlayers}, frost edges {env.FrostEdges:F2}");
                if (registry.TryGetFirst(out StarfallDirector starfall))
                    sb.Append($"\nstarfall events {starfall.Count}, pending {starfall.Server_Pending}");
            }
            sb.Append($"\nkeys: {Keys(d)}");
            return sb.ToString();
        }

        private static string Keys(LegConditionDirector d)
        {
            if (d.Settings == null) return string.Empty;
            var sb = new StringBuilder();
            foreach (LegConditionSO c in d.Settings.Conditions)
                if (c != null) sb.Append(sb.Length > 0 ? "|" : string.Empty).Append(c.Key);
            return sb.ToString();
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "set", "<key>", "put a leg condition on the board (mid-leg: takes effect now)", a => Set(a.String(0, "normal")));
            Command(console, "reroll", string.Empty, "free reroll from the shuffle bag", _ => Reroll());
            Command(console, "starfall", string.Empty, "one starfall now (valid spot ahead of the train)", _ => Starfall());
            Command(console, "status", string.Empty, "condition, rerolls, price, environment", _ => Status());
        }
    }
}
