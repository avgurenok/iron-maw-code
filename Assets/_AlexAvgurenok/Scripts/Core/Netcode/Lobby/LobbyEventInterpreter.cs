using Avgurenok.API;
using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Services.Lobbies;
using Unity.Services.Lobbies.Models;
using UnityEngine;

namespace Avgurenok.Core
{
    public sealed class LobbyEventInterpreter : ILobbyEventInterpreter
    {
        /// <summary>
        /// Internal lobby state snapshot holding only primitive data, independent of the read-only SDK models.
        /// </summary>
        private sealed class LobbySnapshot
        {
            /// <summary>Lobby host id.</summary>
            public string HostId { get; }

            /// <summary>playerId -> (key -> value), all player data as strings.</summary>
            public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> PlayerData { get; }

            /// <summary>key -> value lobby data.</summary>
            public IReadOnlyDictionary<string, string> LobbyData { get; }

            public LobbySnapshot(
                string hostId,
                IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> playerData,
                IReadOnlyDictionary<string, string> lobbyData)
            {
                HostId = hostId;
                PlayerData = playerData;
                LobbyData = lobbyData;
            }
        }

        public Lobby CurrentActualLobby { get; private set; } = null;

        public event Action<Lobby, Player> OnPlayerJoined;
        /// <summary>Raised when a player leaves; the string is the player id.</summary>
        public event Action<Lobby, string> OnPlayerLeft;

        /// <summary>Raised when a player's readiness key value changes.</summary>
        public event Action<Lobby, Player, bool> OnPlayerReadyChanged;

        /// <summary>Raised on any player data change, readiness included.</summary>
        public event Action<Lobby, Player> OnPlayerDataChanged;

        public event Action<Lobby, string> OnHostChanged;

        /// <summary>
        /// Raised when a lobby key is added, changed, or removed (DataObject == null means removed).
        /// </summary>
        public event Action<Lobby, string, DataObject> OnLobbyDataChanged;

        /// <summary>
        /// Raised when the local player is kicked, via the SDK KickedFromLobby callback before the service stops
        /// (unlike OnPlayerLeft, which needs a successful GetLobby). Passes the last known lobby state.
        /// </summary>
        public event Action<Lobby> OnIWasKicked;

        /// <summary>
        /// Raised when the lobby is destroyed (closed by host or deleted by the server), via the SDK
        /// LobbyDeleted callback before the service stops. Passes the last known lobby state.
        /// </summary>
        public event Action<Lobby> OnLobbyDestroyed;

        private LobbySnapshot _snapshot;
        private readonly object _lock = new object();
        private readonly string _readinessKey;

        public LobbyEventInterpreter(string readinessKey = Keys.IsReady)
        {
            _readinessKey = readinessKey
                ?? throw new ArgumentNullException(nameof(readinessKey));
        }

        /// <summary>
        /// Sets the initial lobby state without raising events. Call once before the first <see cref="ApplyChanges"/>.
        /// </summary>
        public void Setup(Lobby lobby)
        {
            if (lobby == null) throw new ArgumentNullException(nameof(lobby));
            CurrentActualLobby = lobby;
            lock (_lock)
            {
                _snapshot = BuildSnapshot(lobby);
            }
        }

        /// <summary>
        /// Diffs the new lobby state against the snapshot and raises events.
        /// With no snapshot yet, just stores the state silently.
        /// </summary>
        public void ApplyChanges(Lobby newLobby)
        {
            if (newLobby == null) throw new ArgumentNullException(nameof(newLobby));
            CurrentActualLobby = newLobby;
            LobbySnapshot snapshot;

            lock (_lock)
            {
                if (_snapshot == null)
                {
                    _snapshot = BuildSnapshot(newLobby);
                    return;
                }

                snapshot = _snapshot;
            }

            // Detect outside the lock: raising events under it risks deadlocks.
            DetectPlayerChanges(snapshot, newLobby);
            DetectHostChange(snapshot, newLobby);
            DetectLobbyDataChanges(snapshot, newLobby);

            lock (_lock)
            {
                _snapshot = BuildSnapshot(newLobby);
            }
        }

        /// <summary>
        /// Called by <see cref="LobbyUpdateService"/> on the SDK KickedFromLobby callback; raises
        /// <see cref="OnIWasKicked"/>. Must be called BEFORE the service stops.
        /// </summary>
        public void NotifyKicked()
        {
            Debug.Log("[LobbyEventInterpreter] Local player was kicked.");
            OnIWasKicked?.Invoke(CurrentActualLobby);
        }

        /// <summary>
        /// Called by <see cref="LobbyUpdateService"/> on the SDK LobbyDeleted callback; raises
        /// <see cref="OnLobbyDestroyed"/>. Must be called BEFORE the service stops.
        /// </summary>
        public void NotifyLobbyDestroyed()
        {
            Debug.Log("[LobbyEventInterpreter] Lobby was destroyed.");
            OnLobbyDestroyed?.Invoke(CurrentActualLobby);
        }

        /// <summary>
        /// Forgets the lobby entirely so "are we in a lobby" checks don't see a stale lobby after leaving.
        /// </summary>
        public void Reset()
        {
            CurrentActualLobby = null;
            lock (_lock)
            {
                _snapshot = null;
            }
        }

        private void DetectPlayerChanges(LobbySnapshot snapshot, Lobby newLobby)
        {
            var oldPlayerData = snapshot.PlayerData;
            var newPlayers = newLobby.Players ?? Enumerable.Empty<Player>();
            var newDict = newPlayers.ToDictionary(p => p.Id);

            // Joined
            foreach (var player in newPlayers)
            {
                if (!oldPlayerData.ContainsKey(player.Id))
                    OnPlayerJoined?.Invoke(CurrentActualLobby, player);
            }

            // Left
            foreach (var oldId in oldPlayerData.Keys)
            {
                if (!newDict.ContainsKey(oldId))
                {
                    // The player is gone from the lobby, so only the id is passed.
                    OnPlayerLeft?.Invoke(CurrentActualLobby, oldId);
                }
            }

            // Data changes for existing players
            foreach (var player in newPlayers)
            {
                if (!oldPlayerData.TryGetValue(player.Id, out var oldData))
                    continue;

                DetectPlayerDataChanges(oldData, player);
            }
        }

        private void DetectPlayerDataChanges(
            IReadOnlyDictionary<string, string> oldData,
            Player newPlayer)
        {
            var newData = ExtractPlayerData(newPlayer);

            bool oldReady = GetReadyFromData(oldData);
            bool newReady = GetReadyFromData(newData);

            if (oldReady != newReady)
                OnPlayerReadyChanged?.Invoke(CurrentActualLobby, newPlayer, newReady);

            if (!DataEquals(oldData, newData))
                OnPlayerDataChanged?.Invoke(CurrentActualLobby, newPlayer);
        }

        private void DetectHostChange(LobbySnapshot snapshot, Lobby newLobby)
        {
            if (snapshot.HostId != newLobby.HostId)
                OnHostChanged?.Invoke(CurrentActualLobby, newLobby.HostId);
        }

        private void DetectLobbyDataChanges(LobbySnapshot snapshot, Lobby newLobby)
        {
            var oldData = snapshot.LobbyData;
            var newData = newLobby.Data ?? new Dictionary<string, DataObject>();

            // Added or changed keys
            foreach (var kvp in newData)
            {
                if (!oldData.TryGetValue(kvp.Key, out var oldValue) || oldValue != kvp.Value.Value)
                    OnLobbyDataChanged?.Invoke(CurrentActualLobby, kvp.Key, kvp.Value);
            }

            // Removed keys
            foreach (var kvp in oldData)
            {
                if (!newData.ContainsKey(kvp.Key))
                    OnLobbyDataChanged?.Invoke(CurrentActualLobby, kvp.Key, null);
            }
        }

        private LobbySnapshot BuildSnapshot(Lobby lobby)
        {
            var playerData = (lobby.Players ?? Enumerable.Empty<Player>())
                .ToDictionary(
                    p => p.Id,
                    p => (IReadOnlyDictionary<string, string>)ExtractPlayerData(p)
                );

            var lobbyData = lobby.Data != null
                ? lobby.Data.ToDictionary(kv => kv.Key, kv => kv.Value.Value)
                : new Dictionary<string, string>();

            return new LobbySnapshot(
                hostId: lobby.HostId,
                playerData: playerData,
                lobbyData: lobbyData
            );
        }

        /// <summary>Extracts player data as a string dictionary.</summary>
        private static Dictionary<string, string> ExtractPlayerData(Player player)
        {
            if (player.Data == null)
                return new Dictionary<string, string>();

            return player.Data.ToDictionary(kv => kv.Key, kv => kv.Value.Value);
        }

        private bool GetReadyFromData(IReadOnlyDictionary<string, string> data)
        {
            if (data == null) return false;

            bool ready = data.TryGetValue(_readinessKey, out var value)
                && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

            return ready;
        }

        private static bool DataEquals(
            IReadOnlyDictionary<string, string> a,
            IReadOnlyDictionary<string, string> b)
        {
            if (a == null && b == null) return true;
            if (a == null || b == null) return false;
            if (a.Count != b.Count) return false;

            foreach (var kvp in a)
            {
                if (!b.TryGetValue(kvp.Key, out var otherValue) || kvp.Value != otherValue)
                    return false;
            }

            return true;
        }
    }
}