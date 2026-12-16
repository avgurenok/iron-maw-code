using System.Collections.Generic;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// One rule for every station revive (altar well fall, unexplained station death, the dead coming back when the crew
    /// docks): the contributor reappears in the station's shared respawn zone (StationRespawnZone) at the far end of the
    /// platform, never on the train.
    /// </summary>
    public static class StationRespawn
    {
        /// <summary>The train stands at a station (not a leg) and the Persecutor is not taking it.</summary>
        public static bool IsSheltered(IRuntimeRegistry registry)
        {
            if (registry == null || !registry.TryGetFirst(out StationDirector stations) || !stations.IsSafeZone) return false;
            return !registry.TryGetFirst(out PersecutorMonster monster) || !monster.IsTrainDoomed;
        }

        /// <summary>
        /// Spawn point of this contributor in the current station's zone. Slot = rank of the client id among the crew, so
        /// simultaneous revivals never share a spot and every machine agrees. False when no site/spot exists (caller falls back).
        /// </summary>
        public static bool TryGetPoint(IRuntimeRegistry registry, ulong clientId, out Vector3 point, out Vector3 lookAt)
        {
            point = default;
            lookAt = default;
            if (!registry.TryGetFirst(out StationDirector stations)) return false;
            StationSite site = stations.GetSite(stations.StationIndex);
            if (site == null || !site.IsComplete)
            {
                Debug.LogWarning($"[{nameof(StationRespawn)}] Station {stations.StationIndex} is not built: no respawn zone.");
                return false;
            }

            List<Vector3> slots = StationRespawnZone.FindArrivalSlots(site);
            if (slots.Count == 0)
            {
                Debug.LogError($"[{nameof(StationRespawn)}] Station {stations.StationIndex} has no valid respawn spot on its platform.");
                return false;
            }

            int rank = 0;
            foreach (PlayerHealth health in registry.GetAll<PlayerHealth>())
                if (health != null && health.OwnerClientId < clientId) rank++;
            point = slots[rank % slots.Count];
            // Plan-based, so it holds even before the entry shell has streamed in: the gate the train comes through.
            lookAt = site.EntryDoorWorld;
            return true;
        }

        /// <summary>
        /// Game-start spawn poses for <paramref name="count"/> players (index = crew order), all around the parked train's
        /// coal box, facing the track. The station is the current one (a later-station join works the same), or the first
        /// when no director exists yet. False when the station or its platform is not ready: the caller uses its old points.
        /// </summary>
        public static bool TryGetSpawnPoses(IRuntimeRegistry registry, int count, out List<Pose> poses)
        {
            poses = new List<Pose>(count);
            ProceduralWorldDirector world = Object.FindAnyObjectByType<ProceduralWorldDirector>();
            if (world == null || world.Railroad == null) return false;

            int index = registry != null && registry.TryGetFirst(out StationDirector stations) ? stations.StationIndex : 0;
            StationSite site = world.Railroad.GetStation(index);
            if (site == null || !site.IsComplete) return false;

            List<Vector3> slots = StationRespawnZone.FindSpawnSlots(site);
            if (slots.Count == 0)
            {
                Debug.LogError($"[{nameof(StationRespawn)}] Station {index} has no valid spawn spot on its platform.");
                return false;
            }

            // Toward the track: station +X is the platform-to-rails direction.
            Quaternion facing = Quaternion.LookRotation(site.transform.right, Vector3.up);
            for (int i = 0; i < count; i++)
                poses.Add(new Pose(slots[i % slots.Count], facing));
            return true;
        }
    }
}
