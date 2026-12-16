using Avgurenok.API;
using Avgurenok.Gameplay;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// Single source of truth for all players. Host-written NetworkList synced to every client,
    /// keyed by LobbyPlayerId (stable across reconnects) with ClientId as a secondary key.
    /// Lobby data (Nickname, ColorIndex, IsReady) comes from the lobby bridge; NGO data (ClientId,
    /// IsConnected) from AnnounceIdentityServerRpc. Converts LobbyPlayerId and ClientId in O(1)
    /// via local caches, without touching Lobby.Players. Spawned by the host as a NetworkPrefab.
    /// </summary>
    [DefaultExecutionOrder(-40)]
    public class PlayerRegistry : NetworkBehaviour, IPlayerRegistry, IDisposable
    {
        public List<PlayerInfo> AllPlayers => GetAll();

        // Source of truth; only the host writes.
        private readonly NetworkList<PlayerInfo> _players = new();

        // Local O(1) lookup caches on every client.
        private readonly Dictionary<FixedString64BytesComparer, int> _indexByLobbyId = new();
        private readonly Dictionary<ulong, int> _indexByClientId = new();

        // Player component containers register in RuntimeRegistry on their own NetworkObject;
        // we just track them so PlayerRegistry stays the single public entry point.
        private readonly Dictionary<string, IRuntimable> _containersByLobbyId = new();
        private IDisposable _containerSubscription;

        /// <summary>Raised on all clients when the list changes.</summary>
        public event Action<PlayerInfo> OnPlayerRegistered;
        public event Action<PlayerInfo> OnPlayerUpdated;
        public event Action<string> OnPlayerUnregistered; // lobbyPlayerId

        public event Action OnActivated;
        public event Action OnDeactivated;

        public bool IsActive { get; private set; } = false;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            Debug.Log($"[PlayerRegistry] OnNetworkSpawn START, IsServer={IsServer}, IsClient={IsClient}, NetworkObjectId={NetworkObjectId}");
            var registry = ServiceLocator.Resolve<IRuntimeRegistry>();
            registry.Register((IPlayerRegistry)this);
            _players.OnListChanged += HandleListChanged;
            RebuildCache();

            _containerSubscription = registry.Subscribe<PlayerComponentsContainer>(
                onAdd: HandleContainerRegistered,
                onRemove: HandleContainerUnregistered);

            IsActive = true;
            OnActivated?.Invoke();
            Debug.Log($"[PlayerRegistry] OnNetworkSpawn COMPLETE, IsActive={IsActive}");
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            var registry = ServiceLocator.Resolve<IRuntimeRegistry>();
            registry.Unregister((IPlayerRegistry)this);
            _players.OnListChanged -= HandleListChanged;
            _indexByLobbyId.Clear();
            _indexByClientId.Clear();

            _containerSubscription?.Dispose();
            _containerSubscription = null;
            UnsubscribeAllPendingContainers();
            _containersByLobbyId.Clear();

            IsActive = false;
            OnDeactivated?.Invoke();
        }

        public override void OnDestroy()
        {
            base.OnDestroy();
            Debug.Log($"[PlayerRegistry] OnDestroy: Someone destroyed me. IsActive={IsActive}");
        }

        // Server_* methods are host-local; the IsServer guard makes accidental client calls no-ops.

        /// <summary>
        /// Updates a player's lobby data (Nickname, ColorIndex, IsReady); NGO fields are left alone.
        /// Idempotent. Unknown players are pre-registered with ClientId = 0 until they announce themselves.
        /// </summary>
        public void Server_UpdateLobbyData(PlayerInfo info)
        {
            if (!IsServer) return;
            if (!IsActive)
            {
                Debug.LogWarning($"[{nameof(PlayerRegistry)}] PlayerRegistry has not been spawned yet.");
                return;
            }

            if (TryGetIndexByLobbyId(info.LobbyPlayerId.ToString(), out int idx))
            {
                // Merge onto the existing entry (keeps NGO data and any future fields); overwrite only lobby-owned fields.
                var merged = _players[idx];
                merged.Nickname = info.Nickname;
                merged.ColorIndex = info.ColorIndex;
                merged.IsReady = info.IsReady;
                merged.BestMeters = info.BestMeters;
                merged.HasBestMeters = info.HasBestMeters;
                merged.HairColor = info.HairColor;
                merged.HasHairColor = info.HasHairColor;

                _players[idx] = merged;
                Debug.Log($"[PlayerRegistry] LobbyData updated: {merged.LobbyPlayerId} nick={merged.Nickname} color={merged.ColorIndex} ready={merged.IsReady}");
                return;
            }

            // Joined the lobby before connecting to Relay; ClientId arrives later.
            info.ClientId = 0;
            info.IsConnected = false;
            _players.Add(info);
            Debug.Log($"[PlayerRegistry] Pre-registered from Lobby: {info.LobbyPlayerId} nick={info.Nickname}");
        }

        /// <summary>
        /// Updates a player's NGO data (ClientId, IsConnected). Creates a stub entry if the lobby data hasn't arrived yet.
        /// </summary>
        public void Server_UpdateNetworkData(string lobbyPlayerId, ulong clientId)
        {
            if (!IsServer) return;
            if (!IsActive)
            {
                Debug.LogWarning($"[{nameof(PlayerRegistry)}] PlayerRegistry has not been spawned yet.");
                return;
            }

            if (TryGetIndexByLobbyId(lobbyPlayerId, out int idx))
            {
                var existing = _players[idx];
                existing.ClientId = clientId;
                existing.IsConnected = true;
                _players[idx] = existing;
                Debug.Log($"[PlayerRegistry] NetworkData updated: {lobbyPlayerId} clientId={clientId}");
                return;
            }

            var stub = new PlayerInfo
            {
                LobbyPlayerId = lobbyPlayerId,
                ClientId = clientId,
                IsConnected = true,
            };
            _players.Add(stub);
            Debug.Log($"[PlayerRegistry] Pre-registered from NGO: {lobbyPlayerId} clientId={clientId}");
        }

        /// <summary>Marks a player connected/disconnected without removing them, so they can reconnect.</summary>
        public void Server_SetConnected(ulong clientId, bool connected)
        {

            if (!IsServer) return;
            if (!IsActive)
            {
                Debug.LogWarning($"[{nameof(PlayerRegistry)}] PlayerRegistry has not been spawned yet.");
                return;
            }
            if (!TryGetIndexByClientId(clientId, out int idx)) return;

            var info = _players[idx];
            info.IsConnected = connected;
            _players[idx] = info;
        }

        /// <summary>Removes a player entirely (e.g. after a reconnect timeout).</summary>
        public void Server_UnregisterPlayer(string lobbyPlayerId)
        {
            if (!IsServer) return;
            if (!IsActive)
            {
                Debug.LogWarning($"[{nameof(PlayerRegistry)}] PlayerRegistry has not been spawned yet.");
                return;
            }
            if (!TryGetIndexByLobbyId(lobbyPlayerId, out int idx)) return;
            _players.RemoveAt(idx);
        }

        /// <summary>
        /// The client's only write path into the registry, called right after connecting. It sends only its
        /// LobbyPlayerId; the host takes ClientId from SenderClientId, so it cannot be spoofed.
        /// </summary>
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        public void AnnounceIdentityServerRpc(FixedString64Bytes lobbyPlayerId, RpcParams rpcParams = default)
        {
            Debug.Log("The player announces himself in the system.");
            if (!IsActive)
            {
                Debug.LogWarning($"[{nameof(PlayerRegistry)}] PlayerRegistry has not been spawned yet.");
                return;
            }
            Server_UpdateNetworkData(lobbyPlayerId.ToString(), rpcParams.Receive.SenderClientId);
        }

        // Resolvers (all clients, O(1)). Never use Lobby.Players for LobbyPlayerId <-> ClientId conversion.

        public bool TryResolve(string lobbyPlayerId, out PlayerInfo info)
        {
            if (!IsActive)
            {
                Debug.LogWarning($"[{nameof(PlayerRegistry)}] PlayerRegistry has not been spawned yet.");
                info = default;
                return false;
            }
            info = default;
            if (!TryGetIndexByLobbyId(lobbyPlayerId, out int idx)) return false;
            info = _players[idx];
            return true;
        }

        public bool TryResolve(ulong clientId, out PlayerInfo info)
        {
            if (!IsActive)
            {
                Debug.LogWarning($"[{nameof(PlayerRegistry)}] PlayerRegistry has not been spawned yet.");
                info = default;
                return false;
            }
            info = default;
            if (!TryGetIndexByClientId(clientId, out int idx)) return false;
            info = _players[idx];

            // Temporary diagnostic.
            if (info.Nickname.IsEmpty)
                Debug.LogWarning($"[PlayerRegistry] TryResolve({clientId}): entry found, but Nickname is empty. " +
                                 $"IsConnected={info.IsConnected}, LobbyId={info.LobbyPlayerId}");

            return true;
        }


        public bool TryGetClientId(string lobbyPlayerId, out ulong clientId)
        {
            if (!IsActive)
            {
                Debug.LogWarning($"[{nameof(PlayerRegistry)}] PlayerRegistry has not been spawned yet.");
                clientId = default;
                return false;
            }
            clientId = 0;
            if (!TryResolve(lobbyPlayerId, out var info)) return false;
            clientId = info.ClientId;
            return true;
        }

        public bool TryGetLobbyPlayerId(ulong clientId, out string lobbyPlayerId)
        {
            if (!IsActive)
            {
                Debug.LogWarning($"[{nameof(PlayerRegistry)}] PlayerRegistry has not been spawned yet.");
                lobbyPlayerId = default;
                return false;
            }
            lobbyPlayerId = null;
            if (!TryResolve(clientId, out var info)) return false;
            lobbyPlayerId = info.LobbyPlayerId.ToString();
            return true;
        }

        /// <summary>Snapshot of all players (allocates a List).</summary>
        public List<PlayerInfo> GetAll()
        {
            if (!IsActive)
            {
                Debug.LogWarning($"[{nameof(PlayerRegistry)}] PlayerRegistry has not been spawned yet.");
                return default;
            }
            var result = new List<PlayerInfo>(_players.Count);
            foreach (var p in _players) result.Add(p);
            return result;
        }

        /// <summary>Allocation-free iteration.</summary>
        public void ForEach(Action<PlayerInfo> action)
        {
            if (!IsActive)
            {
                Debug.LogWarning($"[{nameof(PlayerRegistry)}] PlayerRegistry has not been spawned yet.");
                return;
            }
            foreach (var p in _players) action(p);
        }

        // Race: containers register in their OnNetworkSpawn, but LobbyPlayerId resolves a few frames
        // later, so wait for OnIdentityResolved when needed.

        private void HandleContainerRegistered(PlayerComponentsContainer container)
        {
            if (container.IsIdentityResolved)
            {
                StoreContainer(container);
                return;
            }

            container.OnIdentityResolved += StoreContainer;
        }

        private void HandleContainerUnregistered(PlayerComponentsContainer container)
        {
            container.OnIdentityResolved -= StoreContainer;

            if (!string.IsNullOrEmpty(container.LobbyPlayerId))
                _containersByLobbyId.Remove(container.LobbyPlayerId);
        }

        private void StoreContainer(PlayerComponentsContainer container)
        {
            container.OnIdentityResolved -= StoreContainer;
            _containersByLobbyId[container.LobbyPlayerId] = container;
        }

        private void UnsubscribeAllPendingContainers()
        {
            // In case a container was still waiting for OnIdentityResolved when we despawned.
            var registry = ServiceLocator.Resolve<IRuntimeRegistry>();
            foreach (var container in registry.GetAll<PlayerComponentsContainer>())
                container.OnIdentityResolved -= StoreContainer;
        }

        public bool TryResolveContainer<T>(string lobbyPlayerId, out T container) where T : class, IRuntimable
        {
            container = null;
            if (string.IsNullOrEmpty(lobbyPlayerId)) return false;

            if (_containersByLobbyId.TryGetValue(lobbyPlayerId, out var stored) && stored is T typed)
            {
                container = typed;
                return true;
            }
            return false;
        }

        private void HandleListChanged(NetworkListEvent<PlayerInfo> e)
        {
            RebuildCache();

            switch (e.Type)
            {
                case NetworkListEvent<PlayerInfo>.EventType.Add:
                    OnPlayerRegistered?.Invoke(e.Value);
                    break;
                case NetworkListEvent<PlayerInfo>.EventType.Value:
                    OnPlayerUpdated?.Invoke(e.Value);
                    break;
                case NetworkListEvent<PlayerInfo>.EventType.Remove:
                case NetworkListEvent<PlayerInfo>.EventType.RemoveAt:
                    OnPlayerUnregistered?.Invoke(e.Value.LobbyPlayerId.ToString());
                    break;
            }
        }

        private void RebuildCache()
        {
            _indexByLobbyId.Clear();
            _indexByClientId.Clear();

            for (int i = 0; i < _players.Count; i++)
            {
                var p = _players[i];
                _indexByLobbyId[new FixedString64BytesComparer(p.LobbyPlayerId)] = i;

                // Only connected players are indexed by ClientId (IsConnected means it's assigned, even if 0).
                if (p.IsConnected)
                    _indexByClientId[p.ClientId] = i;
            }
        }

        private bool TryGetIndexByLobbyId(string lobbyId, out int idx)
        {
            var key = new FixedString64BytesComparer(new Unity.Collections.FixedString64Bytes(lobbyId));
            return _indexByLobbyId.TryGetValue(key, out idx);
        }

        private bool TryGetIndexByClientId(ulong clientId, out int idx)
            => _indexByClientId.TryGetValue(clientId, out idx);

        public void Dispose()
        {
            _players.Dispose();
        }
    }

    /// <summary>Dictionary-key wrapper for FixedString64Bytes.</summary>
    internal readonly struct FixedString64BytesComparer : IEquatable<FixedString64BytesComparer>
    {
        private readonly Unity.Collections.FixedString64Bytes _value;
        public FixedString64BytesComparer(Unity.Collections.FixedString64Bytes v) => _value = v;

        public bool Equals(FixedString64BytesComparer other) => _value.Equals(other._value);
        public override int GetHashCode() => _value.GetHashCode();
    }
}
