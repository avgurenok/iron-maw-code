using Avgurenok.API;
using Avgurenok.Gameplay;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>Floating origin (WorldOrigin on RunSystems). Host only.</summary>
    public class WorldCheats : CheatModule
    {
        public override string Title => "World";

        /// <summary>Shifts the world so the train sits near (0,0,0), like docking does past the threshold. Docked only unless forced.</summary>
        public string Rebase(bool force, float deltaZ = 0f)
        {
            if (!Gate(nameof(Rebase)) || !TryOrigin(out WorldOrigin origin)) return null;
            if (!TrainCheats.TryTrain(out TrainAuthority train)) return "no train";
            if (!force && (!TrainCheats.TryStations(out StationDirector stations) || stations.Phase != StationPhase.Docked))
                return "not Docked (add 'force' to shift anyway)";
            // An explicit delta re-tests a shift where the crew stands now (the auto rebase already centered the train).
            Vector3 delta = deltaZ != 0f ? new Vector3(0f, 0f, deltaZ) : origin.SnapDelta(train.transform.position);
            if (delta == Vector3.zero) return $"train at {train.transform.position}: already near the origin";
            origin.Server_Rebase(delta);
            return $"rebase by {delta} queued (applies next frame)";
        }

        public override string Status() => TryOrigin(out WorldOrigin origin)
            ? $"offset {origin.LocalOffset}, epoch {origin.Epoch}" + (TrainCheats.TryTrain(out TrainAuthority train) ? $", train at {train.transform.position}" : string.Empty)
            : "no WorldOrigin";

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "rebase", "[force|now] [deltaZ]", "shift the world so the train is near (0,0,0) (Docked only unless 'force'); " +
                    "deltaZ (e.g. 1024) shifts by exactly that along Z, for re-testing where the crew stands ('now' = Docked check kept)",
                a => Rebase(a.String(0, string.Empty).ToLowerInvariant() == "force", a.Float(1, 0f)));
            Command(console, "status", string.Empty, "world origin offset, epoch and train position", _ => Status());
        }

        private static bool TryOrigin(out WorldOrigin origin)
        {
            origin = null;
            return ServiceLocator.TryResolve(out IRuntimeRegistry registry) && registry.TryGetFirst(out origin);
        }
    }
}
