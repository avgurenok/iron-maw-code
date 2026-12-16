using Avgurenok.API;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Server: lays a leg's authored pickups (LegProfile.Loot) beside its track once the train is docked at the departure
    /// station and the leg is built. Positions are meters along the track from that station's exit gate plus a sideways
    /// offset, dropped onto the ground under them, so the layout survives any turns the seed puts into the leg.
    /// Loose items behind a station are despawned by StationDirector as usual. Recreated with the run.
    /// </summary>
    public class LegLootSpawner : NetworkBehaviour
    {
        [Tooltip("Pickups never lie closer than this to the next station's entry gate, m.")]
        [SerializeField, Min(0f)] private float _entryGateClearance = 40f;
        [Tooltip("Spawn height above the ground hit, m (the item settles onto it).")]
        [SerializeField, Min(0f)] private float _dropHeight = 0.4f;

        [Header("Finish-leg heaps")]
        [Tooltip("Meters before the next entry gate where the arrival autopilot takes over (nose + trigger distance).")]
        [SerializeField, Min(0f)] private float _arrivalAllowance = 60f;
        [Tooltip("Safety factor on a finish-leg heap.")]
        [SerializeField, Min(1f)] private float _finishMargin = 1.15f;
        [SerializeField, Min(1)] private int _maxHeap = 12;

        private StationDirector _stations;
        private RunSystems _systems;
        private TrainAuthority Train => _systems != null ? _systems.Train : null; // Null until the train spawns here.
        private int _spawnedFor = -1;
        private readonly Queue<(HeldItemBase Prefab, Vector3 At, float Yaw)> _crateQueue = new();
        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private float _nextDropAt;

        [Tooltip("Seconds between two pieces dropped into a loot crate.")]
        [SerializeField, Min(0.05f)] private float _crateDropInterval = 0.3f;

        private void Awake()
        {
            _systems = RunSystems.Of(this);
            _stations = RunSystems.Find<StationDirector>(this);
        }

        private void Update()
        {
            if (!IsServer || !IsSpawned || Train == null) return;
            Server_DropQueued();
            if (_stations.Phase != StationPhase.Docked) return;
            int leg = _stations.StationIndex;
            if (leg == _spawnedFor) return;
            if (!_stations.Server_TryGetExitDoorOffset(leg, out float exit)) return;
            if (!_stations.Server_TryGetEntryDoorOffset(leg + 1, out float entry)) return;

            _spawnedFor = leg;
            Server_Spawn(leg, exit, entry - _entryGateClearance, entry - _arrivalAllowance);
        }

        /// <summary>Lumps that carry the train from a dead fire at <paramref name="along"/> to the arrival.</summary>
        private int FinishCount(LegLootEntry entry, float along, float arrivalOffset)
        {
            float perPiece = FuelRules.PressureOf(entry.Prefab);
            TrainPressureSystem boiler = _systems.Pressure;
            if (perPiece <= 0f || boiler == null) return entry.Count;
            float need = BoilerRange.PressureFor(Mathf.Max(0f, arrivalOffset - along), boiler.Server_DrainAt(0f),
                Train.NominalSpeed, Train.NominalPressure);
            return Mathf.Clamp(Mathf.CeilToInt(need * _finishMargin / perPiece), entry.Count, Mathf.Max(entry.Count, _maxHeap));
        }

        private void Server_Spawn(int leg, float exitOffset, float lastOffset, float arrivalOffset)
        {
            LegProfile rules = _stations.RulesFor(leg);
            TrainPath path = Train.Path;
            if (rules.Loot == null || rules.Loot.Length == 0 || path == null) return;

            // Deterministic per seed and leg: the heaps look the same on every run of the seed.
            var rng = new DeterministicRNG(DeterministicRNG.Derive((ulong)(leg + 1), "LegLoot"));
            int spawned = 0;
            for (int entryIndex = 0; entryIndex < rules.Loot.Length; entryIndex++)
            {
                LegLootEntry entry = rules.Loot[entryIndex];
                if (entry == null || entry.Prefab == null) continue;
                float along = Mathf.Min(exitOffset + entry.AlongMeters, lastOffset);
                Quaternion rotation = path.GetRotation(along);
                Vector3 right = Vector3.ProjectOnPlane(rotation * Vector3.right, Vector3.up).normalized;
                Vector3 forward = Vector3.ProjectOnPlane(rotation * Vector3.forward, Vector3.up).normalized;
                Vector3 center = path.GetPosition(along) + right * entry.SideMeters;
                int count = entry.FinishLeg ? FinishCount(entry, along, arrivalOffset) : Mathf.Max(1, entry.Count);
                if (entry.FinishLeg)
                    Debug.Log($"[{nameof(LegLootSpawner)}] Leg {leg}: finish heap of {count} {entry.Prefab.name} at {entry.AlongMeters:F0} m " +
                              $"({arrivalOffset - along:F0} m left to the arrival).", this);

                if (entry.InCrate)
                {
                    if (TryFindCrate(leg, entryIndex, out LegLootCrate crate))
                    {
                        for (int i = 0; i < count; i++) _crateQueue.Enqueue((entry.Prefab, crate.Box.DropPoint(i, rng), crate.transform.eulerAngles.y));
                        spawned += count;
                        continue;
                    }
                    Debug.LogWarning($"[{nameof(LegLootSpawner)}] Leg {leg}: no crate for loot entry {entryIndex} ({entry.Prefab.name}), laid on the ground.", this);
                }

                for (int i = 0; i < count; i++)
                {
                    float angle = rng.Range(0f, Mathf.PI * 2f), radius = Mathf.Sqrt(rng.Range(0f, 1f)) * entry.Spread;
                    Vector2 jitter = count > 1 ? new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius : Vector2.zero;
                    Vector3 at = center + right * jitter.x + forward * jitter.y;
                    if (!TryGround(at, out Vector3 ground))
                    {
                        Debug.LogWarning($"[{nameof(LegLootSpawner)}] Leg {leg}: no ground under {entry.Prefab.name} at " +
                                         $"{entry.AlongMeters:F0} m / side {entry.SideMeters:F0} m, skipped.", this);
                        continue;
                    }

                    float yaw = rng.Range(0f, 360f);
                    HeldItemBase item = Instantiate(entry.Prefab, ground + Vector3.up * _dropHeight, Quaternion.Euler(0f, yaw, 0f) * entry.Prefab.transform.rotation);
                    item.NetworkObject.Spawn(destroyWithScene: true);
                    item.Server_ReleaseAsFreshSpawnSettled(1.5f, 0.5f);
                    spawned++;
                }
            }
            Debug.Log($"[{nameof(LegLootSpawner)}] Leg {leg}: {spawned} authored pickups beside the track.", this);
        }

        private bool TryFindCrate(int leg, int entry, out LegLootCrate crate)
        {
            foreach (LegLootCrate candidate in _registry.Value.GetAll<LegLootCrate>())
                if (candidate != null && candidate.Leg == leg && candidate.Entry == entry)
                {
                    crate = candidate;
                    return true;
                }
            crate = null;
            return false;
        }

        // One piece per interval, layer by layer, so a crate heap settles instead of bursting apart (as the station box).
        private void Server_DropQueued()
        {
            if (_crateQueue.Count == 0 || Time.time < _nextDropAt) return;
            _nextDropAt = Time.time + _crateDropInterval;
            (HeldItemBase prefab, Vector3 at, float yaw) = _crateQueue.Dequeue();
            float heading = 90f * UnityEngine.Random.Range(0, 4) + UnityEngine.Random.Range(-4f, 4f);
            HeldItemBase item = Instantiate(prefab, at, Quaternion.Euler(0f, yaw + heading, 0f) * prefab.transform.rotation);
            item.NetworkObject.Spawn(destroyWithScene: true);
            item.Server_ReleaseAsFreshSpawnSettled(2f, 0.4f);
        }

        private static bool TryGround(Vector3 at, out Vector3 ground)
        {
            ground = at;
            if (!Physics.Raycast(at + Vector3.up * 30f, Vector3.down, out RaycastHit hit, 80f, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore)) return false;
            ground = hit.point;
            return true;
        }
    }
}
