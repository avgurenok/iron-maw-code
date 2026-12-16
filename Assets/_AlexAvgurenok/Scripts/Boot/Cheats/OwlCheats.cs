using Avgurenok.API;
using Avgurenok.Gameplay;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>The owl (OwlDirector / OwlMonster). Host only.</summary>
    public class OwlCheats : CheatModule
    {
        public override string Title => "Owl";

        /// <summary>Disables automatic visits (cheat visits still spawn).</summary>
        public bool AutoDisabled
        {
            get => OwlDirector.Server_CheatAutoDisabled;
            set => OwlDirector.Server_CheatAutoDisabled = value;
        }

        /// <summary>Every attack is this kind; null = random.</summary>
        public OwlAttack? ForcedAttack
        {
            get => OwlMonster.Server_CheatForcedAttack;
            set => OwlMonster.Server_CheatForcedAttack = value;
        }

        /// <summary>Fixed commit window in seconds; 0 = normal.</summary>
        public float Window
        {
            get => OwlMonster.Server_CheatWindow;
            set => OwlMonster.Server_CheatWindow = value < 0f ? 0f : value;
        }

        /// <summary>Spawns a visit now. <paramref name="attacks"/> &lt;= 0 rolls the count, <paramref name="grace"/> &lt; 0 rolls the head start.</summary>
        public string Spawn(int attacks = 3, float grace = -1f)
        {
            if (!Gate(nameof(Spawn)) || !TryDirector(out OwlDirector director)) return null;
            if (director.Server_ActiveOwl != null) return "an owl is already here (owl.leave first)";
            OwlMonster owl = director.Server_SpawnVisit(attacks, grace);
            return owl != null ? $"owl spawned with {owl.AttacksLeft} attacks" : "director refused (no prefab?)";
        }

        /// <summary>Skips the head start: the hunt begins now.</summary>
        public string AttackNow()
        {
            if (!Gate(nameof(AttackNow)) || !TryOwl(out OwlMonster owl)) return null;
            owl.Server_SkipGrace();
            return "hunt starts now";
        }

        public string Leave()
        {
            if (!Gate(nameof(Leave)) || !TryOwl(out OwlMonster owl)) return null;
            owl.Server_Leave();
            return "owl leaves";
        }

        /// <summary>Kills the owl as if knifed; the corpse falls where it is.</summary>
        public string Kill()
        {
            if (!Gate(nameof(Kill)) || !TryOwl(out OwlMonster owl)) return null;
            owl.Server_Die(-owl.transform.forward);
            return "owl killed";
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "spawn", "[attacks=3] [grace=-1]", "owl visit now (0 attacks / -1 grace = rolled)",
                a => Spawn(a.Int(0, 3), a.Float(1, -1f)));
            Command(console, "attack", string.Empty, "skip the head start", _ => AttackNow());
            Command(console, "leave", string.Empty, "the owl flies away", _ => Leave());
            Command(console, "kill", string.Empty, "kill the owl (corpse with meat)", _ => Kill());
            Command(console, "force", "[dive/skim/any]", "force the attack kind", a =>
            {
                string kind = a.Count > 0 ? a.String(0, "any").ToLowerInvariant() : "any";
                ForcedAttack = kind switch { "dive" => OwlAttack.Dive, "skim" => OwlAttack.Skim, _ => null };
                return $"attack kind: {(ForcedAttack.HasValue ? ForcedAttack.Value.ToString() : "random")}";
            });
            Command(console, "window", "[seconds=0]", "fixed commit window (0 = normal)",
                a => $"window {((Window = a.Float(0, 0f)) > 0f ? $"{Window:F2} s" : "normal")}");
            Command(console, "auto", "[on/off]", "toggle automatic visits",
                a => $"auto visits {((AutoDisabled = !a.Bool(0, AutoDisabled)) ? "off" : "on")}");
        }

        public override string Status()
        {
            if (!IsServer || !ServiceLocator.TryResolve(out IRuntimeRegistry registry)
                || !registry.TryGetFirst(out OwlDirector director)) return string.Empty;
            OwlMonster owl = director.Server_ActiveOwl;
            string visit = owl != null
                ? $"{owl.State} attacks={owl.AttacksLeft} wounds={owl.Wounds} window={owl.Server_Window:F2} grace={owl.Server_GraceLeft:F0} anger={owl.Server_Anger:F2}"
                : $"exposure={director.Server_Exposure:F0}/{director.Server_Threshold:F0} cooldown={director.Server_CooldownLeft:F0}";
            if (AutoDisabled) visit += " auto=off";
            if (ForcedAttack.HasValue) visit += $" force={ForcedAttack.Value}";
            return visit;
        }

        private bool TryDirector(out OwlDirector director)
        {
            director = null;
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry) && registry.TryGetFirst(out director)) return true;
            Refuse(nameof(OwlDirector), "not spawned (no locomotive?).");
            return false;
        }

        private bool TryOwl(out OwlMonster owl)
        {
            owl = null;
            if (TryDirector(out OwlDirector director)) owl = director.Server_ActiveOwl;
            if (owl != null) return true;
            Refuse(nameof(OwlMonster), "no owl right now (owl.spawn).");
            return false;
        }
    }
}
