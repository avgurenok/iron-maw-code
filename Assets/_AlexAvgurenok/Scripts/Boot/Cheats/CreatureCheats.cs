using Avgurenok.API;
using Avgurenok.Gameplay;
using System.Text;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>Meat dogs (MeatDogDirector / MeatDogHerd). Host only.</summary>
    public class CreatureCheats : CheatModule
    {
        public override string Title => "Dogs";

        /// <summary>Disables herd spawning along the route (cheat herds still spawn).</summary>
        public bool SpawnAlongRouteDisabled
        {
            get => MeatDogDirector.Server_CheatSpawnDisabled;
            set => MeatDogDirector.Server_CheatSpawnDisabled = value;
        }

        /// <summary>
        /// Spawns a herd <paramref name="meters"/> ahead of the local player.
        /// </summary>
        public string SpawnHerd(int count = 4, float meters = 14f)
        {
            if (!Gate(nameof(SpawnHerd)) || !TryDirector(out MeatDogDirector director)
                || !TryLocalPlayer(nameof(SpawnHerd), out PlayerComponentsContainer player)) return null;

            Vector3 forward = Vector3.ProjectOnPlane(player.CameraController.transform.forward, Vector3.up).normalized;
            if (forward.sqrMagnitude < 0.01f) forward = player.Root.forward;
            Vector3 home = player.Root.position + forward * meters;

            MeatDogHerd herd = director.Server_SpawnHerd(home, float.MaxValue, Mathf.Max(1, count));
            if (herd == null) return "director refused (nav not ready or no prefab)";
            Log($"herd of {herd.Server_PendingDogs} queued at {home:F1}.");
            return $"herd of {herd.Server_PendingDogs} spawning {meters:F0} m ahead";
        }

        /// <summary>Spawns an aggressive (mating season) herd <paramref name="meters"/> ahead; it attacks on its own.</summary>
        public string SpawnMatingHerd(int count = 5, float meters = 18f)
        {
            if (!Gate(nameof(SpawnMatingHerd)) || !TryDirector(out MeatDogDirector director)
                || !TryLocalPlayer(nameof(SpawnMatingHerd), out PlayerComponentsContainer player)) return null;

            Vector3 forward = Vector3.ProjectOnPlane(player.CameraController.transform.forward, Vector3.up).normalized;
            if (forward.sqrMagnitude < 0.01f) forward = player.Root.forward;
            Vector3 home = player.Root.position + forward * meters;

            MeatDogHerd herd = director.Server_SpawnHerd(home, float.MaxValue, Mathf.Max(1, count));
            if (herd == null) return "director refused (nav not ready or no prefab)";
            herd.Aggressive = true;
            herd.Retaliates = false;
            return $"aggressive herd of {herd.Server_PendingDogs} spawning {meters:F0} m ahead";
        }

        /// <summary>The nearest herd attacks the local player now.</summary>
        public string AggroNearest()
        {
            if (!Gate(nameof(AggroNearest)) || !TryDirector(out MeatDogDirector director)
                || !TryLocalPlayer(nameof(AggroNearest), out PlayerComponentsContainer player)) return null;

            MeatDogHerd best = null;
            float bestD = float.MaxValue;
            foreach (MeatDogHerd herd in director.Server_Herds)
            {
                if (herd.AliveCount == 0) continue;
                float d = (herd.Centroid - player.Root.position).sqrMagnitude;
                if (d < bestD) { bestD = d; best = herd; }
            }
            if (best == null) return "no herd with living dogs";
            best.Server_Attack(player);
            return $"herd ×{best.AliveCount} {Mathf.Sqrt(bestD):F0} m away attacks";
        }

        public void PanicAll()
        {
            if (!Gate(nameof(PanicAll)) || !TryDirector(out MeatDogDirector director)) return;
            director.Server_PanicAll();
        }

        /// <summary>Removes all herds (corpses and meat stay).</summary>
        public void ClearAll()
        {
            if (!Gate(nameof(ClearAll)) || !TryDirector(out MeatDogDirector director)) return;
            for (int i = director.Server_Herds.Count - 1; i >= 0; i--) director.Server_DespawnHerd(director.Server_Herds[i]);
        }

        /// <summary>Wounds every living dog as if knifed by the local player.</summary>
        public void WoundAll()
        {
            if (!Gate(nameof(WoundAll)) || !TryDirector(out MeatDogDirector director)) return;
            Vector3 from = LocalPlayer() != null ? LocalPlayer().Root.position : Vector3.zero;
            foreach (MeatDogHerd herd in director.Server_Herds)
                foreach (MeatDog dog in new System.Collections.Generic.List<MeatDog>(herd.Dogs))
                    dog.Server_Wound(from);
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "spawn", "[count=4] [meters=14]", "herd in front of the local player",
                a => SpawnHerd(a.Int(0, 4), a.Float(1, 14f)));
            Command(console, "mating", "[count=5] [meters=18]", "aggressive herd in front of the local player",
                a => SpawnMatingHerd(a.Int(0, 5), a.Float(1, 18f)));
            Command(console, "aggro", "", "nearest herd attacks the local player", _ => AggroNearest());
            Command(console, "panic","every herd panics", PanicAll);
            Command(console, "wound", "one knife wound to every living dog", WoundAll);
            Command(console, "clear", "despawn every herd", ClearAll);
            Command(console, "route", "[on/off]", "toggle herd spawning along the route",
                a => $"route spawn {((SpawnAlongRouteDisabled = !a.Bool(0, !SpawnAlongRouteDisabled)) ? "off" : "on")}");
        }

        public override string Status()
        {
            if (!IsServer || !ServiceLocator.TryResolve(out IRuntimeRegistry registry)
                || !registry.TryGetFirst(out MeatDogDirector director)) return string.Empty;
            var sb = new StringBuilder();
            sb.Append($"nav={(director.Server_NavReady ? "ready" : "scanning")} herds={director.Server_Herds.Count}");
            foreach (MeatDogHerd herd in director.Server_Herds)
                sb.Append($" [{herd.Mood} ×{herd.AliveCount}]");
            if (SpawnAlongRouteDisabled) sb.Append(" route-spawn=off");
            return sb.ToString();
        }

        private bool TryDirector(out MeatDogDirector director)
        {
            director = null;
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry) && registry.TryGetFirst(out director)) return true;
            Refuse(nameof(MeatDogDirector), "not spawned (no locomotive?).");
            return false;
        }
    }
}
