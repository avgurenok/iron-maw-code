using System;
using System.Collections.Generic;
using System.Text;
using Avgurenok.API;
using Avgurenok.Gameplay;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>Anomalous (cursed) Remnants: spawn one of each curse near the local player, list, clear. Host only.</summary>
    public class AnomalyCheats : CheatModule
    {
        public override string Title => "Anomaly";

        /// <summary>
        /// Spawns a cursed big Remnant <paramref name="meters"/> in front of the local player (prefab from the settings
        /// table, or <paramref name="prefabName"/>). Returns the spawned item or null.
        /// </summary>
        public Remnant Spawn(AnomalyType type, float meters = 3f, string prefabName = null, float side = 0f)
        {
            if (!Gate(nameof(Spawn)) || !TryLocalPlayer(nameof(Spawn), out PlayerComponentsContainer player)) return null;
            if (!TryGetSettings(out AnomalySettingsSO settings)) { Refuse(nameof(Spawn), "no AnomalySettingsSO on LegRules"); return null; }
            if (type == AnomalyType.None) { Refuse(nameof(Spawn), "type None"); return null; }

            Remnant prefab = null;
            if (!string.IsNullOrEmpty(prefabName))
            {
                foreach (AnomalySettingsSO.PrefabEntry e in settings.Prefabs)
                    if (e.Prefab != null && e.Prefab.name.IndexOf(prefabName, StringComparison.OrdinalIgnoreCase) >= 0) prefab = e.Prefab;
            }
            if (prefab == null) prefab = settings.PickPrefab(UnityEngine.Random.value);
            if (prefab == null) { Refuse(nameof(Spawn), "settings have no big Remnant prefabs"); return null; }

            Transform root = player.Root;
            Vector3 at = root.position + root.forward * meters + root.right * side + Vector3.up * 0.8f;
            Remnant item = UnityEngine.Object.Instantiate(prefab, at, Quaternion.Euler(0f, root.eulerAngles.y, 0f));
            item.Server_SetAnomaly(type, settings, UnityEngine.Random.value);
            item.NetworkObject.Spawn(destroyWithScene: true);
            Log($"spawned {type} {prefab.name} ${item.Money}");
            return item;
        }

        /// <summary>One of each curse in a row in front of the local player.</summary>
        public string SpawnAll(float meters = 4f)
        {
            var sb = new StringBuilder();
            int i = 0;
            foreach (AnomalyType type in (AnomalyType[])Enum.GetValues(typeof(AnomalyType)))
            {
                if (type == AnomalyType.None) continue;
                Remnant item = Spawn(type, meters, null, (i++ - 2) * 1.8f);
                if (item != null) sb.Append($"{type} ${item.Money}; ");
            }
            return sb.ToString();
        }

        /// <summary>Removes every live anomalous Remnant.</summary>
        public int ClearAll()
        {
            if (!Gate(nameof(ClearAll)) || !ServiceLocator.TryResolve(out IRuntimeRegistry registry)) return 0;
            var all = new List<AnomalousRemnant>(AnomalyEffects.All(registry));
            int count = 0;
            foreach (AnomalousRemnant a in all)
            {
                if (a == null || a.Item == null || !a.Item.IsSpawned) continue;
                a.Item.Server_RemoveFromWorld();
                count++;
            }
            return count;
        }

        public override string Status()
        {
            if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry)) return "no registry";
            var sb = new StringBuilder();
            IReadOnlyList<AnomalousRemnant> all = AnomalyEffects.All(registry);
            sb.Append($"live {all.Count}");
            foreach (AnomalousRemnant a in all) if (a != null && a.Item != null) sb.Append("\n  ").Append(a.Describe());
            if (IsServer && registry.TryGetFirst(out LandmarkLootSpawner spawner))
            {
                int pending = spawner.Server_CountPendingAnomalies(out string text);
                sb.Append($"\nwaiting {pending}: {text}\nrolled legs: {string.Join(",", spawner.Server_AnomalyLegs)}");
            }
            sb.Append($"\nfuel x{AnomalyEffects.FuelDrainMultiplier(registry):F2}, persecutor x{AnomalyEffects.PersecutorSpeedMultiplier(registry):F2}, owl mark {AnomalyEffects.Server_AnyOwlMark(registry)}");
            return sb.ToString();
        }

        private static bool TryGetSettings(out AnomalySettingsSO settings)
        {
            settings = null;
            if (!TrainCheats.TryStations(out StationDirector stations) || stations.LegRules == null) return false;
            settings = stations.LegRules.Anomalies;
            return settings != null;
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "spawn", "<lure|drain|beacon|cold|sticky|all> [meters=3] [prefab]", "cursed big Remnant in front of you", a =>
            {
                string kind = a.String(0, "all").ToLowerInvariant();
                if (kind == "all") return SpawnAll(a.Float(1, 4f));
                if (!TryParse(kind, out AnomalyType type)) return $"unknown type '{kind}'";
                Remnant item = Spawn(type, a.Float(1, 3f), a.String(2, null));
                return item != null ? $"{type} {item.name} ${item.Money}" : null;
            });
            Command(console, "roll", "<leg> [count=1]", "curse more waiting Remnants of a built leg (normal spot rules)", a =>
            {
                if (!Gate("roll") || !ServiceLocator.TryResolve(out IRuntimeRegistry registry)
                    || !registry.TryGetFirst(out LandmarkLootSpawner spawner)) return "no loot spawner";
                return $"placed {spawner.Server_ForceAnomalies(a.Int(0, 2), a.Int(1, 1))}";
            });
            Command(console, "clear", "remove every live anomalous Remnant", () => Log($"cleared {ClearAll()}"));
            Command(console, "status", string.Empty, "live and waiting anomalies, effect multipliers", _ => Status());
        }

        private static bool TryParse(string text, out AnomalyType type)
        {
            // Color names work too: green, yellow, magenta, cyan, violet.
            type = text switch
            {
                "lure" or "green" => AnomalyType.Lure,
                "drain" or "yellow" => AnomalyType.Drain,
                "beacon" or "magenta" => AnomalyType.Beacon,
                "cold" or "cyan" => AnomalyType.Cold,
                "sticky" or "violet" => AnomalyType.Sticky,
                _ => AnomalyType.None,
            };
            return type != AnomalyType.None;
        }
    }
}
