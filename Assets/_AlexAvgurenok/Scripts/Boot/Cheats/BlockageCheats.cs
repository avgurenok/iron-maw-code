using Avgurenok.Gameplay;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>Track blockages (StationDirector.Blockages / TrackBlockage). Host only.</summary>
    public class BlockageCheats : CheatModule
    {
        public override string Title => "Blockage";

        /// <summary>Spawns a blockage on the track <paramref name="metersAhead"/> past the nose (cruising only).</summary>
        public string Spawn(TrackBlockageKind kind, float metersAhead = 150f)
        {
            if (!Gate(nameof(Spawn)) || !TrainCheats.TryStations(out StationDirector stations)) return null;
            TrackBlockage blockage = stations.Server_CheatSpawnBlockage(kind, metersAhead, out string reason);
            return blockage != null ? $"{kind} spawned {metersAhead:F0} m ahead ({blockage.Server_SoloSeconds:F0} s solo)" : reason;
        }

        /// <summary>Clears every standing blockage at once (normal removal and loot).</summary>
        public string ClearAll()
        {
            if (!Gate(nameof(ClearAll)) || !TrainCheats.TryStations(out StationDirector stations)) return null;
            return $"cleared {stations.Server_CheatClearBlockages()}";
        }

        /// <summary>Virtual diggers on every standing blockage (added to real ones).</summary>
        public string Dig(int diggers)
        {
            if (!Gate(nameof(Dig)) || !TrainCheats.TryStations(out StationDirector stations)) return null;
            int count = 0;
            foreach (TrackBlockage b in stations.Server_Blockages)
            {
                if (!b.IsBlocking) continue;
                b.Server_SimulatedDiggers = Mathf.Max(0, diggers);
                count++;
            }
            return $"{diggers} virtual digger(s) on {count} blockage(s)";
        }

        public override string Status() =>
            TrainCheats.TryStations(out StationDirector stations) && stations.IsServer ? stations.Server_BlockageStatus() : "no station director";

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "spawn", "[pile|wreck] [meters=150]", "blockage on the track ahead (cruising only)", a =>
            {
                string kind = a.String(0, "pile").ToLowerInvariant();
                return Spawn(kind.StartsWith("w") ? TrackBlockageKind.Wreck : TrackBlockageKind.SnowPile, a.Float(1, 150f));
            });
            Command(console, "clear", "clear every standing blockage now", () => { Log(ClearAll()); });
            Command(console, "dig", "<diggers>", "virtual diggers on every standing blockage (0 = off)", a => Dig((int)a.Float(0, 1f)));
            Command(console, "status", string.Empty, "every live blockage", _ => Status());
        }
    }
}
