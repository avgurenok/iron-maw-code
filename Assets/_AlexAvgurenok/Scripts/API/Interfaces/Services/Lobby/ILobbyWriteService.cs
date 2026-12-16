using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Threading;
using Unity.Services.Lobbies.Models;

namespace Avgurenok.API
{
    internal interface ILobbyWriteService : IService
    {
        UniTask CreateOpenLobbyAsync(string lobbyName, string nickname);
        UniTask CreateFullPrivateLobbyAsync(string lobbyName, string nickname);
        UniTask CreatePasswordLobbyAsync(string lobbyName, string nickname, string password);
        UniTask JoinLobbyByIdAsync(string lobbyId, string nickname);
        UniTask JoinPasswordLobbyByIdAsync(string lobbyId, string nickname, string password);
        UniTask JoinLobbyByCodeAsync(string lobbyCode, string nickname);
        /// <summary>
        /// Single exit point: cancels an in-flight create/join, shuts down NGO, leaves the lobby (the host deletes it)
        /// and resets local state. A repeated call during leaving awaits the same exit. Does not throw on cloud errors.
        /// </summary>
        UniTask LeaveLobbyAndShutdownNetworkManagerAsync(Lobby lobby);
        UniTask UpdateReadinessThreadSafeAsync(Func<bool, bool> updateFunc);
        UniTask RefreshLobbyListAsync();
        /// <summary>Quiet query for matchmaking: joinable lobbies only, throws instead of raising error events.</summary>
        UniTask<List<Lobby>> QueryJoinableLobbiesAsync(TimeSpan timeout, CancellationToken ct);
        /// <summary>Host only, best-effort, never throws: a started run takes no newcomers.</summary>
        UniTask LockLobbyForRunAsync();
        /// <summary>Host only, best-effort, never throws: after a lost run the crew takes newcomers again.</summary>
        UniTask ReopenLobbyAfterRunAsync();
        /// <summary>Host only, best-effort, never throws: writes Keys.CloseReason before the lobby is deleted.</summary>
        UniTask AnnounceLobbyCloseAsync(string reason);
        /// <summary>Local NGO host without Lobby/Relay/Auth (dev offline start, Quick Dispatch's last resort). Not on WebGL.</summary>
        UniTask StartOfflineHostAsync(string nickname);
        /// <summary>Dev only (MPPM loopback crew): joins an offline host on 127.0.0.1 as playerId. Not on WebGL.</summary>
        UniTask JoinLoopbackHostAsync(string playerId);

        event Action<ILobbyUpdater> UpdateServiceInitialized;
        ILobbyUpdater LobbyUpdateService { get; }
    }
}