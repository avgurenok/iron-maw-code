using System;
using System.Collections.Generic;
using System.Text;
using Unity.Collections;
using Unity.Netcode;

namespace Avgurenok.API
{
    /// <summary>
    /// Central store and single source of truth for all players.
    /// Lives on the host and syncs to clients through a NetworkList. Primary key is LobbyPlayerId (stable across
    /// reconnects); secondary key is ClientId (refreshed on reconnect via AnnounceIdentityServerRpc).
    /// Lobby data (Nickname, ColorIndex, IsReady) arrives via LobbyRegistryBridge, NGO data (ClientId, IsConnected)
    /// via AnnounceIdentityServerRpc. Converts LobbyPlayerId and ClientId without touching Lobby.Players,
    /// with O(1) lookups through local dictionary caches on every client.
    /// </summary>
    public interface IPlayerRegistry : IService, IRuntimable
    {
        List<PlayerInfo> AllPlayers { get; }
        event Action<PlayerInfo> OnPlayerRegistered;
        event Action<PlayerInfo> OnPlayerUpdated;
        event Action<string> OnPlayerUnregistered;

        event Action OnActivated;
        event Action OnDeactivated;

        bool IsActive { get; }
        /// <summary>
        /// Updates a player's lobby data (Nickname, ColorIndex, IsReady); ClientId and IsConnected are owned by the
        /// NGO layer (<see cref="AnnounceIdentityServerRpc"/>, <see cref="Server_SetConnected"/>). Idempotent, safe on
        /// every OnPlayerDataChanged. Creates the entry with ClientId = 0 if missing; it is filled in later.
        /// </summary>
        void Server_UpdateLobbyData(PlayerInfo info);
        /// <summary>
        /// Updates a player's NGO data (ClientId, IsConnected). Called from <see cref="AnnounceIdentityServerRpc"/> and
        /// on reconnect. Creates the entry if the lobby event has not arrived yet.
        /// </summary>
        void Server_UpdateNetworkData(string lobbyPlayerId, ulong clientId);
        /// <summary>
        /// Marks the player as disconnected without removing them (waiting for reconnect).
        /// Called by the host from OnClientDisconnectedCallback or LobbyRegistryBridge.
        /// </summary>
        void Server_SetConnected(ulong clientId, bool connected);
        /// <summary>Removes the player entirely (e.g. on reconnect timeout). Called by the host's reconnect-wait coroutine.</summary>
        void Server_UnregisterPlayer(string lobbyPlayerId);

        /// <summary>
        /// The client calls this in its PlayerObject's OnNetworkSpawn, passing only LobbyPlayerId; everything else comes
        /// through Lobby -> LobbyRegistryBridge. The host takes ClientId from RpcParams.Receive.SenderClientId (unforgeable).
        /// </summary>
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        void AnnounceIdentityServerRpc(FixedString64Bytes lobbyPlayerId, RpcParams rpcParams = default);
        /// <summary>All player data by LobbyPlayerId.</summary>
        bool TryResolve(string lobbyPlayerId, out PlayerInfo info);
        /// <summary>All player data by NGO ClientId.</summary>
        bool TryResolve(ulong clientId, out PlayerInfo info);
        /// <summary>LobbyPlayerId → ClientId.</summary>
        bool TryGetClientId(string lobbyPlayerId, out ulong clientId);
        /// <summary>ClientId → LobbyPlayerId.</summary>
        bool TryGetLobbyPlayerId(ulong clientId, out string lobbyPlayerId);
        /// <summary>Snapshot of all players (allocates a List).</summary>
        List<PlayerInfo> GetAll();
        /// <summary>Allocation-free iteration.</summary>
        void ForEach(Action<PlayerInfo> action);

        /// <summary>
        /// Resolves the player's component container (PlayerComponentsContainer etc.) by LobbyPlayerId. PlayerRegistry
        /// tracks RuntimeRegistry itself, so it is the single entry point for both network data and live components.
        /// </summary>
        bool TryResolveContainer<T>(string lobbyPlayerId, out T container) where T : class, IRuntimable;
    }
}