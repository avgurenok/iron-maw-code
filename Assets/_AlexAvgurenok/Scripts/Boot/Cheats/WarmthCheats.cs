using Avgurenok.Gameplay;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>Player warmth (PlayerWarmth, 100 full, 0 death). Server-written, so host only.</summary>
    public class WarmthCheats : CheatModule
    {
        public override string Title => "Warmth";

        /// <summary>Eternal warmth: cold affects nobody (no loss, warmth stays full).</summary>
        public bool EternalWarmth
        {
            get => PlayerWarmth.Server_ColdDisabled;
            set
            {
                if (value == PlayerWarmth.Server_ColdDisabled || !Gate(nameof(EternalWarmth))) return;
                PlayerWarmth.Server_ColdDisabled = value;
                Log($"Eternal warmth {(value ? "ON" : "OFF")}");
            }
        }

        /// <summary>Local player loses amount of warmth (negative warms).</summary>
        public void LoseLocal(float amount)
        {
            if (!Gate(nameof(LoseLocal)) || !TryLocalPlayer(nameof(LoseLocal), out PlayerComponentsContainer player)) return;
            player.Warmth?.Server_AddWarmth(-amount);
        }

        /// <summary>All living players lose amount of warmth (negative warms).</summary>
        public void LoseAll(float amount)
        {
            if (!Gate(nameof(LoseAll))) return;
            foreach (PlayerComponentsContainer player in AllPlayers()) player.Warmth?.Server_AddWarmth(-amount);
        }

        /// <summary>Full warmth for everyone.</summary>
        public void WarmAll() => LoseAll(-PlayerWarmth.Max);

        /// <summary>Local player loses all warmth and dies (statue).</summary>
        public void DrainLocalToDeath() => LoseLocal(PlayerWarmth.Max);

        /// <summary>All unfrozen corpses lose amount of warmth (they freeze into statues at zero).</summary>
        public void CoolCorpses(float amount)
        {
            if (!Gate(nameof(CoolCorpses))) return;
            foreach (MeatCorpse corpse in UnityEngine.Object.FindObjectsByType<MeatCorpse>(UnityEngine.FindObjectsInactive.Exclude))
                corpse.Server_LoseWarmth(amount);
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "eternal", "[on|off]", "cold affects nobody", a => $"eternal={EternalWarmth = a.Bool(0, EternalWarmth)}");
            Command(console, "lose", "<amount>", "local player loses warmth (negative warms)", a => { LoseLocal(a.Float(0, 25f)); return null; });
            Command(console, "loseall", "<amount>", "every player loses warmth", a => { LoseAll(a.Float(0, 25f)); return null; });
            Command(console, "full", "full warmth for everyone", WarmAll);
            Command(console, "freeze", "local player warmth to 0 (HP starts freezing away)", DrainLocalToDeath);
            Command(console, "corpses", "<amount>", "cool unfrozen corpses", a => { CoolCorpses(a.Float(0, 100f)); return null; });
        }

        public override string Status()
        {
            PlayerComponentsContainer local = IsServer ? LocalPlayer() : null;
            PlayerWarmth warmth = local != null ? local.Warmth : null;
            if (warmth == null) return string.Empty;
            return $"eternal={EternalWarmth} local={warmth.Value:F0} stage={warmth.FrostStage}/{PlayerWarmth.FrostStages} rate={warmth.CurrentRate:+0.0;-0.0}/s warming={warmth.IsWarming} home-run={warmth.IsHeadingHome} stunned={warmth.IsStunned}";
        }
    }
}
