using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Server-side meat dog spawner on RunSystems/Monsters (recreated with the run on in-place restart).
    /// Herds spawn ahead along the route, beside the tracks, never on a frost field (the fields are leg terrain now,
    /// FrostFieldBuilder; a scared herd may still flee onto one). Herds left behind with no players nearby are culled;
    /// none spawn near stations.
    /// Cost: herd brains think every _thinkInterval; steering runs per frame only for herds near a living player.
    /// One shared A* graph follows the train (CreatureNavGrid).
    /// </summary>
    public partial class MeatDogDirector : NetworkBehaviour, IRuntimable
    {
        private enum Side : byte { Left, Right, Both }

        private struct PendingSpawn
        {
            public MeatDogHerd Herd;
            public Vector3 Position;
            public Quaternion Rotation;
        }

        [Header("Prefabs")]
        [Tooltip("Dog network prefab spawned for every herd member.")]
        [SerializeField, RequiredValue] private MeatDog _dogPrefab;

        [Header("Spawn along the route")]
        [Tooltip("Master switch for automatic herds ahead of the train (dogs.route cheat toggles it at runtime).")]
        [SerializeField] private bool _spawnAlongRoute = true;
        [Tooltip("Near and far route offset ahead of the train where herds live (m).")]
        [SerializeField] private Vector2 _ahead = new(160f, 520f);
        [Tooltip("Spacing between herds along the route (m).")]
        [SerializeField] private Vector2 _herdSpacing = new(240f, 380f);
        [Tooltip("Lateral distance from the rails (m).")]
        [SerializeField] private Vector2 _lateral = new(40f, 85f);
        [Tooltip("Which side of the rails herds spawn on.")]
        [SerializeField] private Side _side = Side.Left;
        [Tooltip("Dogs per herd (min, max inclusive).")]
        [SerializeField] private Vector2Int _herdSize = new(3, 5);
        [Tooltip("Cap on live herds at once.")]
        [SerializeField, Min(1)] private int _maxHerds = 4;
        [Tooltip("Spawn scatter of dogs around the herd center (m).")]
        [SerializeField, Min(0.5f)] private float _spawnSpread = 4f;
        [Tooltip("No herds closer than this to any station box (m).")]
        [SerializeField, Min(0f)] private float _stationClearance = 45f;
        [Tooltip("Network objects (dogs, anomalies) spawned per frame: a herd trickles in instead of one spike.")]
        [SerializeField, Min(1)] private int _spawnsPerFrame = 1;

        [Tooltip("A herd home keeps this far from any frost field edge (m).")]
        [SerializeField, Min(0f)] private float _frostClearance = 8f;

        [Header("Simulation")]
        [Tooltip("Herd brain tick (s). Lower = snappier mood changes, more CPU.")]
        [SerializeField, Min(0.05f)] private float _thinkInterval = 0.2f;
        [Tooltip("A herd simulates only if a living player is closer than this (m).")]
        [SerializeField, Min(10f)] private float _simulationRadius = 160f;
        [Tooltip("Cull a herd this far behind the train with no players within _cullPlayerRadius (m).")]
        [SerializeField, Min(20f)] private float _cullBehind = 260f;
        [SerializeField, Min(10f)] private float _cullPlayerRadius = 120f;

        [Header("Herd behaviour")]
        [Tooltip("Speeds, radii and timings of Calm / Alert / Panic. Field tooltips inside.")]
        [SerializeField] private MeatDogHerd.Tuning _tuning = MeatDogHerd.Tuning.Default;

        [Header("Navigation (A*, server only)")]
        [Tooltip("Shared A* grid that follows the train. Field tooltips inside.")]
        [SerializeField] private CreatureNavGrid.Settings _navigation = CreatureNavGrid.Settings.Default;

        private readonly List<MeatDogHerd> _herds = new();
        private readonly List<MeatDogThreat> _threats = new();
        private readonly Queue<PendingSpawn> _spawnQueue = new();
        private readonly Dictionary<PlayerComponentsContainer, Vector3> _lastPlayerPositions = new();
        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private RunSystems _systems;
        private TrainAuthority Train => _systems != null ? _systems.Train : null; // Null until the train spawns here.
        private CreatureNavGrid _nav;
        private float _nextThinkAt;
        private float _nextSpawnCheckAt;
        private float _nextSpawnOffset = float.NaN;

        /// <summary>Server-only. Live herds.</summary>
        public IReadOnlyList<MeatDogHerd> Server_Herds => _herds;

        /// <summary>Server-only. Graph is ready (until then dogs steer by ground raycasts).</summary>
        public bool Server_NavReady => _nav != null && _nav.IsReady;

        /// <summary>Cheats: disable spawning along the route (survives game restart).</summary>
        [AutoStaticsCleanup]
        public static bool Server_CheatSpawnDisabled { get; set; }

        private void Awake()
        {
            _systems = RunSystems.Of(this);
            WorldOrigin.Subscribe(this, Server_OnWorldShifted);
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _registry.Value.Register(this);
            if (!IsServer || _systems == null) return;
            // The nav grid scrolls with the train, so it waits for the train to spawn.
            _systems.BindTrain(train =>
            {
                if (!IsSpawned) return null;
                _nav = CreatureNavGrid.Server_Create(train.transform, _navigation);
                return () => { _nav?.Dispose(); _nav = null; };
            });
        }

        private void Server_OnWorldShifted(Vector3 delta)
        {
            if (!IsServer) return;
            _nav?.Server_Shift(delta);
            foreach (MeatDogHerd herd in _herds) herd.Server_Shift(delta);
            for (int i = _spawnQueue.Count; i > 0; i--)
            {
                PendingSpawn spawn = _spawnQueue.Dequeue();
                spawn.Position += delta;
                _spawnQueue.Enqueue(spawn);
            }
            _lastPlayerPositions.Clear(); // else every player reads as sprinting 1 km per think tick
        }

        public override void OnNetworkDespawn()
        {
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            _nav?.Dispose();
            _nav = null;
            _herds.Clear();
            _spawnQueue.Clear();
            base.OnNetworkDespawn();
        }

        private void Update()
        {
            if (!IsServer || !IsSpawned || Train == null) return;
            float now = Time.time;
            SpawnQueued();

            if (now >= _nextThinkAt)
            {
                _nextThinkAt = now + _thinkInterval;
                CollectThreats();
                bool trainScares = Train.ServerSpeed >= _tuning.TrainScareMinSpeed;
                foreach (MeatDogHerd herd in _herds)
                {
                    if (!IsSimulated(herd)) continue;
                    herd.Server_Think(_threats);
                    if (trainScares) herd.Server_ThinkTrain(Train.BoardingZoneColliders, Train.transform.forward);
                }
            }

            float dt = Time.deltaTime;
            foreach (MeatDogHerd herd in _herds)
                if (IsSimulated(herd)) herd.Server_Steer(_threats, dt);

            if (now >= _nextSpawnCheckAt)
            {
                _nextSpawnCheckAt = now + 1f;
                CullHerds();
                if (_spawnAlongRoute && !Server_CheatSpawnDisabled) SpawnAhead();
            }
        }

        private bool IsSimulated(MeatDogHerd herd)
        {
            if (herd.IsEmpty) return false;
            Vector3 c = herd.Centroid;
            foreach (MeatDogThreat t in _threats)
                if (!t.IsMonster && PlanarDistance(t.Position, c) <= _simulationRadius) return true;
            return herd.Mood == MeatDogHerdMood.Panic; // panic plays out even without onlookers
        }

        private void CollectThreats()
        {
            _threats.Clear();
            float dt = Mathf.Max(0.01f, _thinkInterval);

            // Station safe zone: PlayerHealth ignores damage there, so packs treat everyone as sheltered and back off.
            bool safeZone = _registry.Value.TryGetFirst(out StationDirector stations) && stations != null && stations.IsSafeZone;
            foreach (PlayerComponentsContainer player in _registry.Value.GetAll<PlayerComponentsContainer>())
            {
                if (player == null || !player.IsSpawned || player.Health == null || player.Health.IsDead) continue;
                Vector3 pos = player.Root.position;
                float speed = _lastPlayerPositions.TryGetValue(player, out Vector3 last) ? PlanarDistance(pos, last) / dt : 0f;
                _lastPlayerPositions[player] = pos;

                // Riding the train is not running. Geometry, not TrainPassenger.IsOnTrain, which lags after teleports.
                bool onTrain = Train.IsInsideAnyBoardingZone(pos);
                if (onTrain) speed = 0f;
                _threats.Add(new MeatDogThreat
                {
                    Position = pos, PlanarSpeed = speed, Player = player, OnTrain = onTrain || safeZone,
                    Attention = ThreatAttention.Of(player),
                });
            }

            foreach (TrailHunter hunter in _registry.Value.GetAll<TrailHunter>())
                if (hunter != null && hunter.IsSpawned)
                    _threats.Add(new MeatDogThreat { Position = hunter.transform.position, IsMonster = true });

            // A low owl panics a herd like the hunter does; one circling high above doesn't.
            foreach (OwlMonster owl in _registry.Value.GetAll<OwlMonster>())
                if (owl != null && owl.IsSpawned && owl.State is OwlState.Skim or OwlState.Strike or OwlState.Recover or OwlState.Flinch)
                    _threats.Add(new MeatDogThreat { Position = owl.transform.position, IsMonster = true });

            if (_lastPlayerPositions.Count > 16) _lastPlayerPositions.Clear();
        }

        private int _herdSizeDelta; // Server: route difficulty, set by SpawnAhead.
        private const int MinHerdSize = 2;
        private const float DefaultRetaliateChance = 0.35f; // no condition director (offline tests)

        private void SpawnAhead()
        {
            TrainPath path = Train.Path;
            if (path == null || !Train.HasBegunGameplay) return;
            if (_registry.Value.TryGetFirst(out StationDirector stations) && !stations.CurrentLegRules.MeatDogs) return;
            // Route difficulty: dogs are harmless fuel, so later legs get them a little rarer and in smaller herds.
            RouteDifficultySO difficulty = stations != null ? stations.Difficulty : null;
            int leg = stations != null ? stations.StationIndex : 0;
            float spacing = difficulty != null ? difficulty.DogHerdSpacing(leg) : 1f;
            _herdSizeDelta = difficulty != null ? difficulty.DogHerdSizeDelta(leg) : 0;
            LegConditionEffects fx = LegConditions.Effects(_registry.Value);
            if (fx != null)
            {
                spacing *= fx.DogHerdSpacing;
                _herdSizeDelta += fx.DogHerdSizeBonus;
            }

            float trainOffset = Train.ServerPathOffset;
            if (float.IsNaN(_nextSpawnOffset) || _nextSpawnOffset < trainOffset + _ahead.x)
                _nextSpawnOffset = trainOffset + _ahead.x + Random.Range(0f, _herdSpacing.x * spacing * 0.5f);

            int guard = 0;
            while (_nextSpawnOffset <= trainOffset + _ahead.y && _herds.Count < _maxHerds && guard++ < 4)
            {
                float offset = _nextSpawnOffset;
                _nextSpawnOffset += Random.Range(_herdSpacing.x, _herdSpacing.y) * spacing;
                if (offset > path.StopOffset) break;
                TrySpawnHerdAtOffset(path, offset);
            }
        }

        private bool TrySpawnHerdAtOffset(TrainPath path, float offset)
        {
            Vector3 rail = path.GetPosition(offset);
            Vector3 along = path.GetPosition(offset + 1f) - rail;
            along.y = 0f;
            if (along.sqrMagnitude < 0.0001f) return false;
            along.Normalize();
            Vector3 left = Vector3.Cross(along, Vector3.up);

            float sign = _side switch
            {
                Side.Left => 1f,
                Side.Right => -1f,
                _ => Random.value < 0.5f ? 1f : -1f,
            };
            Vector3 outward = left * sign;
            Vector3 home = rail + outward * Random.Range(_lateral.x, _lateral.y);
            if (!TryGround(home, out home) || NearStation(home) || NearFrost(home)) return false;

            int size = Random.Range(_herdSize.x, _herdSize.y + 1) + _herdSizeDelta;
            Server_SpawnHerd(home, offset, Mathf.Max(MinHerdSize, size));
            return true;
        }

        /// <summary>
        /// Server-only. Queues a herd of <paramref name="count"/> dogs around <paramref name="home"/>; its members
        /// appear over the next frames (_spawnsPerFrame), so AliveCount starts at 0 (see Server_PendingDogs).
        /// </summary>
        public MeatDogHerd Server_SpawnHerd(Vector3 home, float routeOffset, int count)
        {
            if (!IsServer || _dogPrefab == null || _nav == null) return null;
            var herd = new MeatDogHerd(home, routeOffset, _tuning, _nav);

            for (int i = 0; i < count; i++)
            {
                Vector2 r = Random.insideUnitCircle * _spawnSpread;
                Vector3 at = home + new Vector3(r.x, 0f, r.y);
                if (!TryGround(at, out at)) at = home;
                _spawnQueue.Enqueue(new PendingSpawn { Herd = herd, Position = at, Rotation = Quaternion.Euler(0f, Random.value * 360f, 0f) });
                herd.Server_PendingDogs++;
            }

            // Leg condition: mating season packs attack first; elsewhere a herd may strike back when hit.
            LegConditionEffects fx = LegConditions.Effects(_registry.Value);
            herd.Aggressive = fx != null && fx.DogsAggressive;
            herd.Retaliates = !herd.Aggressive && Random.value < (fx != null ? fx.DogRetaliateChance : DefaultRetaliateChance);

            _herds.Add(herd);
            return herd;
        }

        private void SpawnQueued()
        {
            for (int n = 0; n < _spawnsPerFrame && _spawnQueue.Count > 0; n++)
            {
                PendingSpawn s = _spawnQueue.Dequeue();
                if (!_herds.Contains(s.Herd)) continue; // despawned while queued
                s.Herd.Server_PendingDogs--;
                MeatDog dog = Instantiate(_dogPrefab, s.Position, s.Rotation);
                dog.NetworkObject.Spawn(destroyWithScene: true);
                s.Herd.Server_Add(dog);
            }
        }

        /// <summary>Server-only. Removes a herd (carcasses and meat stay).</summary>
        public void Server_DespawnHerd(MeatDogHerd herd)
        {
            if (!IsServer || herd == null) return;
            foreach (MeatDog dog in new List<MeatDog>(herd.Dogs))
                if (dog != null && dog.IsSpawned) dog.NetworkObject.Despawn(destroy: true);
            herd.Server_PendingDogs = 0;
            _herds.Remove(herd);
        }

        /// <summary>Server-only. Panics every herd as if struck nearby.</summary>
        public void Server_PanicAll()
        {
            foreach (MeatDogHerd herd in _herds) herd.Server_Panic(herd.Centroid + Vector3.forward * 3f);
        }

        private void CullHerds()
        {
            float trainOffset = Train.ServerPathOffset;
            for (int i = _herds.Count - 1; i >= 0; i--)
            {
                MeatDogHerd herd = _herds[i];
                if (herd.Server_PendingDogs > 0) continue; // still trickling in
                if (herd.IsEmpty)
                {
                    _herds.RemoveAt(i); // wiped out: carcasses and statues are world items
                    continue;
                }

                if (herd.RouteOffset >= trainOffset - _cullBehind) continue;
                if (AnyPlayerWithin(herd.Centroid, _cullPlayerRadius)) continue;
                Server_DespawnHerd(herd);
            }
        }

        private bool AnyPlayerWithin(Vector3 point, float radius)
        {
            foreach (MeatDogThreat t in _threats)
                if (!t.IsMonster && PlanarDistance(t.Position, point) <= radius) return true;
            return false;
        }

        private bool TryGround(Vector3 point, out Vector3 ground)
        {
            ground = point;
            Vector3 origin = new(point.x, point.y + 30f, point.z);
            if (!Physics.Raycast(origin, Vector3.down, out RaycastHit hit, 60f, _navigation.GroundMask, QueryTriggerInteraction.Ignore))
                return false;
            // A roof, facade or the ice below the shore is not pasture: ground must be at track level.
            if (Mathf.Abs(hit.point.y - point.y) > 1.5f) return false;
            ground = hit.point;
            return true;
        }

        private bool NearFrost(Vector3 point)
        {
            float margin = _frostClearance + _spawnSpread;
            IReadOnlyList<FrostAnomalyZone> zones = FrostAnomalyZone.All;
            for (int i = 0; i < zones.Count; i++)
                if (zones[i] != null && zones[i].ContainsPlanar(point, margin)) return true;
            return false;
        }

        private bool NearStation(Vector3 point)
        {
            RailroadGenerator world = Train.Path != null ? Train.Path.Railroad : null;
            if (world == null || !_registry.Value.TryGetFirst(out StationDirector stations)) return false;

            int k = stations.StationIndex;
            for (int index = Mathf.Max(0, k - 1); index <= k + 2; index++)
            {
                StationSite site = world.GetStation(index);
                if (site == null) continue;
                if (site.Contains(point)) return true;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 probe = point + Quaternion.Euler(0f, i * 45f, 0f) * Vector3.forward * _stationClearance;
                    probe.y = site.transform.position.y + 1f;
                    if (site.Contains(probe)) return true;
                }
            }
            return false;
        }

        private static float PlanarDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }
    }
}
