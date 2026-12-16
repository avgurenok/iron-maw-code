using Avgurenok.Gameplay;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>Leg persecutor (PersecutorMonster, spawned by StationDirector). Host only.</summary>
    public class PersecutorCheats : CheatModule
    {
        public override string Title => "Persecutor";

        /// <summary>Legs without the monster. Enabling also despawns the current one.</summary>
        public bool Disabled
        {
            get => StationDirector.Server_PersecutorDisabled;
            set
            {
                if (value == StationDirector.Server_PersecutorDisabled || !Gate(nameof(Disabled))) return;
                StationDirector.Server_PersecutorDisabled = value;
                if (value && TryStations(out StationDirector stations)) stations.Server_DespawnPersecutor();
                Log($"Persecutor {(value ? "DISABLED" : "enabled (from the next leg)")}");
            }
        }

        /// <summary>Removes the current leg's monster (the next leg gets its own again).</summary>
        public void Despawn()
        {
            if (!Gate(nameof(Despawn)) || !TryStations(out StationDirector stations)) return;
            stations.Server_DespawnPersecutor();
        }

        /// <summary>The monster stops and sulks, as when the train reaches a station.</summary>
        public void Frustrate()
        {
            if (!Gate(nameof(Frustrate)) || !TryMonster(nameof(Frustrate), out PersecutorMonster monster)) return;
            monster.Server_Frustrate();
        }

        public override string Status()
        {
            if (!IsServer || !TrainCheats.TryTrain(out TrainAuthority train) || !TrainCheats.TryStations(out StationDirector stations)) return string.Empty;
            PersecutorMonster monster = stations.Server_Persecutor;
            if (monster == null) return $"none disabled={Disabled}";
            float behind = train.CurrentPathOffset - monster.PathOffset;
            string fed = monster.TryGetComponent(out PersecutorFeeding feeding) && feeding.Server_Appetite != null
                ? $" fed={feeding.Server_Appetite.SecondsBought:F0}s paid={feeding.Server_Appetite.PaidMeals} free={feeding.Server_Appetite.FreeMeals} " +
                  $"sleepLeft={monster.Server_SleepRemaining:F0}s pulled={feeding.Server_PulledCount}"
                : string.Empty;
            return $"state={monster.State} {monster.StateTime:F0}s behind={behind:F0}m speed={monster.Speed:F1} fatigue={monster.Fatigue:P0} mercy={monster.Server_Mercy:F2} catches={monster.Server_Catches} sacrifices={monster.Server_Sacrifices} nextSacrifice={monster.Server_SacrificePower:F2}{fed} disabled={Disabled}";
        }

        /// <summary>
        /// Drops food on the rails <paramref name="ahead"/> m in front of the monster: meat pieces or whole clean bodies
        /// (ownerless player corpses, 4 meat). Returns the number spawned.
        /// </summary>
        public int Bait(bool bodies, int count, float ahead)
        {
            if (!Gate(nameof(Bait)) || !TryMonster(nameof(Bait), out PersecutorMonster monster)) return 0;
            TrainPath path = monster.Path;
            if (path == null) { Refuse(nameof(Bait), "monster has no path yet."); return 0; }
            NetworkObject prefab = FindPrefab(bodies ? typeof(PlayerCorpse) : typeof(Meat));
            if (prefab == null) { Refuse(nameof(Bait), $"no {(bodies ? nameof(PlayerCorpse) : nameof(Meat))} prefab in the network prefab lists."); return 0; }

            Vector3 at = path.GetPosition(monster.PathOffset + ahead) + Vector3.up * 1f;
            count = Mathf.Clamp(count, 1, 60);
            for (int i = 0; i < count; i++)
            {
                Vector3 position = at + new Vector3(Random.Range(-2f, 2f), 0.3f * i, Random.Range(-2f, 2f));
                if (bodies)
                    PlayerCorpse.Server_Spawn(prefab, position, Quaternion.Euler(0f, Random.Range(0f, 360f), 0f), ulong.MaxValue,
                        PlayerWarmth.Max, ForgottenDamageState.Dead, PlayerHealth.MeatPiecesFor(ForgottenDamageState.Clean));
                else
                    Meat.Server_Spawn(prefab, position, Random.insideUnitSphere);
            }
            Log($"baited {count}× {(bodies ? "body" : "meat")} {ahead:F0} m ahead of the monster");
            return count;
        }

        private static NetworkObject FindPrefab(System.Type component)
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null) return null;
            foreach (NetworkPrefabsList list in nm.NetworkConfig.Prefabs.NetworkPrefabsLists)
            foreach (NetworkPrefab entry in list.PrefabList)
                if (entry.Prefab != null && entry.Prefab.GetComponent(component) != null)
                    return entry.Prefab.GetComponent<NetworkObject>();
            return null;
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "off", "no persecutor on legs (despawns the current one)", () => Disabled = true);
            Command(console, "on", "persecutor back from the next leg", () => Disabled = false);
            Command(console, "despawn", "remove the current leg's monster", Despawn);
            Command(console, "frustrate", "monster stops and sulks", Frustrate);
            Command(console, "bait", "<meat|body> [count] [m ahead]", "drop food on the rails ahead of the monster", a =>
            {
                bool bodies = a.String(0, "meat").StartsWith("b", System.StringComparison.OrdinalIgnoreCase);
                return $"spawned {Bait(bodies, a.Int(1, 1), a.Float(2, 60f))}";
            });
        }

        private bool TryStations(out StationDirector stations)
        {
            stations = null;
            if (TrainCheats.TryStations(out stations)) return true;
            Refuse(nameof(StationDirector), "no spawned run systems.");
            return false;
        }

        private bool TryMonster(string command, out PersecutorMonster monster)
        {
            monster = null;
            if (!TryStations(out StationDirector stations)) return false;
            monster = stations.Server_Persecutor;
            if (monster != null) return true;
            Refuse(command, "no persecutor on this leg.");
            return false;
        }
    }
}
