using Avgurenok.Gameplay;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>Player health and death via the PlayerHealth server API. Host only.</summary>
    public class PlayerCheats : CheatModule
    {
        public override string Title => "Players";
        public override string Prefix => "player";

        /// <summary>Nobody takes damage (except via DamageLocal). Cold is disabled separately (warmth.eternal).</summary>
        public bool God
        {
            get => PlayerHealth.Server_CheatInvulnerable;
            set
            {
                if (value == PlayerHealth.Server_CheatInvulnerable || !Gate(nameof(God))) return;
                PlayerHealth.Server_CheatInvulnerable = value;
                Log($"God mode {(value ? "ON" : "OFF")}");
            }
        }

        /// <summary>Running without stamina drain; local to each machine.</summary>
        public bool InfiniteStamina
        {
            get => PlayerStamina.CheatInfinite;
            set
            {
                if (value == PlayerStamina.CheatInfinite || !Gate(nameof(InfiniteStamina), requireServer: false)) return;
                PlayerStamina.CheatInfinite = value;
                Log($"Infinite stamina {(value ? "ON" : "OFF")}");
            }
        }

        /// <summary>Movement speed multiplier for this machine's player (1 = normal, clamped 0.1–20).</summary>
        public float Speed
        {
            get => PlayerController.CheatSpeedMultiplier;
            set
            {
                if (!Gate(nameof(Speed), requireServer: false)) return;
                PlayerController.CheatSpeedMultiplier = UnityEngine.Mathf.Clamp(value, 0.1f, 20f);
                Log($"Speed x{PlayerController.CheatSpeedMultiplier:0.##}");
            }
        }

        /// <summary>Damages the local player through the regular body state chain.</summary>
        public void DamageLocal(int amount)
        {
            if (!Gate(nameof(DamageLocal)) || !TryLocalPlayer(nameof(DamageLocal), out PlayerComponentsContainer player)) return;
            player.Health.Server_ApplyDamage(amount, PlayerDeathCause.Debug);
        }

        public void KillLocal()
        {
            if (!Gate(nameof(KillLocal)) || !TryLocalPlayer(nameof(KillLocal), out PlayerComponentsContainer player)) return;
            player.Health.Server_Kill(PlayerDeathCause.Debug);
        }

        /// <summary>
        /// Kills the local player so it returns as a ghost after the death view. Solo: the last-ghost grace (11 s) then
        /// ends the run unless restart.defeat is off.
        /// </summary>
        public void GhostLocal()
        {
            if (!Gate(nameof(GhostLocal)) || !TryLocalPlayer(nameof(GhostLocal), out PlayerComponentsContainer player)) return;
            player.Health.Server_Kill(PlayerDeathCause.Debug);
        }

        /// <summary>Kills the player of one client (a remote one too), e.g. to turn an MPPM clone into a ghost.</summary>
        public string KillClient(ulong clientId)
        {
            if (!Gate(nameof(KillClient))) return null;
            foreach (PlayerComponentsContainer player in AllPlayers())
            {
                if (player.Health.OwnerClientId != clientId) continue;
                player.Health.Server_Kill(PlayerDeathCause.Debug);
                return $"client {clientId} killed";
            }
            return $"no player for client {clientId}";
        }

        public void KillAll()
        {
            if (!Gate(nameof(KillAll))) return;
            foreach (PlayerComponentsContainer player in AllPlayers()) player.Health.Server_Kill(PlayerDeathCause.Debug);
        }

        /// <summary>Revives all dead players (full health, at the crew cage gathering point).</summary>
        public void ReviveAll()
        {
            if (!Gate(nameof(ReviveAll))) return;
            foreach (PlayerComponentsContainer player in AllPlayers())
                if (player.Health.IsDead) player.Health.Server_Revive();
        }

        public override string Status()
        {
            if (!IsServer) return string.Empty;
            int alive = 0, dead = 0, ghosts = 0;
            foreach (PlayerComponentsContainer player in AllPlayers())
            {
                if (player.Health.IsDead) dead++; else alive++;
                if (player.Ghost != null && player.Ghost.IsGhost) ghosts++;
            }
            return $"alive={alive} dead={dead} ghosts={ghosts} god={God} stamina∞={InfiniteStamina} speed=x{Speed:0.##}";
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "damage", "<amount>", "damage the local player", a => { DamageLocal(a.Int(0, 25)); return null; });
            Command(console, "kill", "[clientId]", "kill the local player, or the one with this client id (MPPM tests)", a =>
            {
                if (!a.Has(0)) { KillLocal(); return null; }
                return KillClient((ulong)a.Int(0));
            });
            Command(console, "killall", "kill every player", KillAll);
            Command(console, "ghost", "kill the local player into a ghost (solo: restart.defeat off first)", GhostLocal);
            Command(console, "revive", "revive every dead player aboard", ReviveAll);
            Command(console, "god", "[on|off]", "no damage for anyone", a => $"god={God = a.Bool(0, God)}");
            Command(console, "speed", "[multiplier]", "movement speed x (no arg = back to 1, local)",
                a => $"speed=x{Speed = a.Float(0, 1f):0.##}");
            Command(console, "stamina", "[on|off]", "infinite stamina (local)", a => $"stamina∞={InfiniteStamina = a.Bool(0, InfiniteStamina)}");
        }
    }
}
