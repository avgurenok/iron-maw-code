using Avgurenok.API;
using Avgurenok.Gameplay;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>Hunter (TrailHuntDirector / TrailHunter) and its strike. Host only.</summary>
    public class HunterCheats : CheatModule
    {
        public override string Title => "Hunter";

        /// <summary>No automatic hunts (forced ones still spawn). Turning it on also despawns live hunters.</summary>
        public bool Disabled
        {
            get => TrailHuntDirector.Server_CheatDisabled;
            set
            {
                if (value == TrailHuntDirector.Server_CheatDisabled) return;
                TrailHuntDirector.Server_CheatDisabled = value;
                if (value && IsServer && ServiceLocator.TryResolve(out IRuntimeRegistry registry)
                    && registry.TryGetFirst(out TrailHuntDirector director))
                    Log($"hunter off: {director.Server_DespawnAll()} live hunters despawned.");
            }
        }

        /// <summary>
        /// Starts a hunt on every living player away from home with a long enough trail, skipping tier, isolation,
        /// telegraph and cooldown. Returns the number of hunts started.
        /// </summary>
        public int ForceHuntAll()
        {
            if (!Gate(nameof(ForceHuntAll)) || !TryDirector(out TrailHuntDirector director)) return 0;

            int started = 0;
            foreach (PlayerComponentsContainer player in AllPlayers())
            {
                PlayerTrailRecorder recorder = player.GetComponentInChildren<PlayerTrailRecorder>(true);
                if (recorder != null && director.Server_ForceHunt(recorder)) started++;
            }
            Log($"force hunt: {started} started.");
            return started;
        }

        /// <summary>Hunter strike on the local player, as if it approached from the front.</summary>
        public void StrikeLocal()
        {
            if (!Gate(nameof(StrikeLocal)) || !TryLocalPlayer(nameof(StrikeLocal), out PlayerComponentsContainer player)) return;
            Strike(player);
        }

        public void StrikeAll()
        {
            if (!Gate(nameof(StrikeAll))) return;
            foreach (PlayerComponentsContainer player in AllPlayers()) Strike(player);
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "off", "no automatic hunts, despawn live hunters (hunter.hunt still forces one)", () => Disabled = true);
            Command(console, "on", "automatic hunts back", () => Disabled = false);
            Command(console, "hunt", string.Empty, "force a hunt on every eligible player", _ => $"{ForceHuntAll()} hunts started");
            Command(console, "strike", "hunter strike on the local player", StrikeLocal);
            Command(console, "strikeall", "hunter strike on every player", StrikeAll);
        }

        public override string Status()
        {
            if (!IsServer || !ServiceLocator.TryResolve(out IRuntimeRegistry registry)) return string.Empty;
            int hunters = 0;
            foreach (TrailHunter _ in registry.GetAll<TrailHunter>()) hunters++;
            string moods = registry.TryGetFirst(out TrailHuntDirector director) ? director.Server_DescribeMoods() : string.Empty;
            return $"{(Disabled ? "OFF; " : string.Empty)}active hunters={hunters}; moods: {moods}";
        }

        private static void Strike(PlayerComponentsContainer player) =>
            player.Warmth?.Server_ApplyHunterStrike(player.Root.position + player.Root.forward * 2f);

        private bool TryDirector(out TrailHuntDirector director)
        {
            director = null;
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry) && registry.TryGetFirst(out director)) return true;
            Refuse(nameof(TrailHuntDirector), "not in the scene.");
            return false;
        }
    }
}
