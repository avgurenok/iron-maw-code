using Avgurenok.Gameplay;
using System.Collections.Generic;
using System.Linq;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.GameFlow
{
    /// <summary>Server-side teardown of one run's network objects, shared by the in-place restart and the lost-run return.</summary>
    internal static class GameSessionCleanup
    {
        /// <summary>
        /// Despawns everything dynamic (players, items, monster), then the run systems, then the train. In-scene
        /// objects (player registry, relays) and <paramref name="keep"/> stay. Returns how many objects were despawned.
        /// </summary>
        public static int ServerDespawnGame(NetworkObject keep)
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsServer) return 0;

            var snapshot = nm.SpawnManager.SpawnedObjectsList.ToList();
            var trains = new List<NetworkObject>();
            var runs = new List<NetworkObject>();
            int despawned = 0;

            foreach (NetworkObject netObject in snapshot)
            {
                if (netObject == null || !netObject.IsSpawned) continue;
                if (keep != null && netObject == keep) continue;

                if (netObject.TryGetComponent<TrainAuthority>(out _))
                {
                    trains.Add(netObject);
                    continue;
                }
                if (netObject.TryGetComponent<RunSystems>(out _))
                {
                    runs.Add(netObject);
                    continue;
                }
                if (netObject.InScenePlaced) continue;

                netObject.Despawn(destroy: true);
                despawned++;
            }

            // Run systems before the train: they close the run (stats) while the train still reports its distance.
            foreach (NetworkObject run in runs)
            {
                if (run == null || !run.IsSpawned) continue;
                run.Despawn(destroy: !run.InScenePlaced);
                despawned++;
            }

            // Train last, so NGO doesn't reparent its attached players/items to the root.
            foreach (NetworkObject train in trains)
            {
                if (train == null || !train.IsSpawned) continue;
                // NGO won't destroy an in-scene train on clients; the caller removes the husk (restart) or unloads its scene.
                train.Despawn(destroy: !train.InScenePlaced);
                despawned++;
            }

            Debug.Log($"[{nameof(GameSessionCleanup)}] Despawned {despawned} network objects (trains: {trains.Count}, run systems: {runs.Count}).");
            return despawned;
        }
    }
}
