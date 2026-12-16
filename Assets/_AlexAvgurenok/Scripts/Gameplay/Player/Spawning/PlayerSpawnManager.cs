using Avgurenok.API;
using Unity.Scripting.LifecycleManagement;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    [DefaultExecutionOrder(-500)]
    public partial class PlayerSpawnManager : MonoBehaviour, IRuntimable, IGameSessionResettable
    {
        [AutoStaticsCleanup]
        public static PlayerSpawnManager Instance { get; private set; }

        [Header("Character")]
        [SerializeField] private NetworkObject playerPrefab;

        [Header("Spawn Points")]
        [SerializeField] private List<Transform> spawnPoints = new();
        [SerializeField] private bool shuffleSpawnPoints = true;

        private readonly Dictionary<ulong, NetworkObject> _players = new();
        public event Action<NetworkObject> OnLocalPlayerReady;

        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
        }

        private void Start()
        {
            var registry = ServiceLocator.Resolve<IRuntimeRegistry>();
            registry.Register(this);
        }

        private void OnDestroy()
        {
            // On exiting Play the Bootstrapper has already cleared ServiceLocator; a missing registry is expected.
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry))
                registry.Unregister(this);

            Instance = null;
        }

        public void ResetForNewGame() => _players.Clear();

        public void NotifyLocalPlayerReady(NetworkObject playerObject)
            => OnLocalPlayerReady?.Invoke(playerObject);

        public void SpawnAllPlayers(List<ulong> clientIds)
        {
            if (!NetcodeGuard.IsServer()) return;

            Debug.Log($"[DIAG] SpawnAllPlayers called, clientIds.Count={clientIds.Count}");

            if (playerPrefab == null)
            {
                Debug.LogError($"[{nameof(PlayerSpawnManager)}] Player prefab is not assigned!");
                return;
            }

            // The station's spawn spots are probed first (the whole crew shares the coal box area); the scene points are the fallback.
            ServiceLocator.TryResolve(out IRuntimeRegistry registry);
            if (!StationRespawn.TryGetSpawnPoses(registry, clientIds.Count, out List<Pose> zone))
            {
                Debug.LogWarning($"[{nameof(PlayerSpawnManager)}] Station spawn zone not available: using the scene spawn points.");
                zone = null;
            }

            var points = new List<Transform>(spawnPoints);
            if (shuffleSpawnPoints) Shuffle(points);

            for (int i = 0; i < clientIds.Count; i++)
                SpawnPlayer(clientIds[i], points, i, zone);
        }

        private void SpawnPlayer(ulong clientId, List<Transform> points, int index, List<Pose> zone)
        {
            Vector3 pos = Vector3.zero;
            Quaternion rot = Quaternion.identity;

            if (zone != null)
            {
                pos = zone[index].position;
                rot = zone[index].rotation;
            }
            else if (points.Count > 0)
            {
                var pt = points[index % points.Count];
                pos = pt.position;
                rot = pt.rotation;
            }
            else
            {
                // No spawn points: line players up.
                pos = new Vector3(index * 2.5f, 0f, 0f);
                Debug.LogWarning($"[{nameof(PlayerSpawnManager)}] No spawn points set; using fallback.");
            }

            var instance = Instantiate(playerPrefab, pos, rot);
            instance.SpawnAsPlayerObject(clientId, destroyWithScene: true);
            _players[clientId] = instance;

            Debug.Log($"[{nameof(PlayerSpawnManager)}] Spawned client {clientId} at {pos}");
        }

        public NetworkObject GetPlayerObject(ulong clientId)
            => _players.TryGetValue(clientId, out var obj) ? obj : null;

        private static void Shuffle<T>(List<T> list)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = UnityEngine.Random.Range(0, i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
        }
    }
}