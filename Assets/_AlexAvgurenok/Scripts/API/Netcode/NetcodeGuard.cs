using System;
using System.Linq;
using System.Linq.Expressions;
using Unity.Netcode;
using Unity.Services.Lobbies.Models;

namespace Avgurenok.API
{
    public static class NetcodeGuard
    {
        public static void ThrowIfNotServer()
        {
            if (IsServer()) return;

            // This check is intentionally lenient at construction time and strict at call time,
            // because NetworkManager starts hosting after the service is created.
            throw new InvalidOperationException(
                "Operation is only valid on the host. " +
                "You do not have sufficient rights to perform this operation.");
        }
        public static bool IsServer()
        {
            var nm = NetworkManager.Singleton;
            return nm != null && nm.isActiveAndEnabled && nm.IsListening && nm.IsServer;
        }
        public static bool IsLocalClient(ulong clientId)
        {
            var nm = NetworkManager.Singleton;
            return nm != null && clientId == nm.LocalClientId;
        }
        public static void ThrowIfPlayerIsNotInLobby(Lobby lobby, string playerId)
        {
            if (!lobby.Players.Any(p => p.Id == playerId))
                throw new ArgumentException("There is no such player in this lobby.", nameof(playerId));
        }
        public static bool CheckIfPlayerIsInLobby(Lobby lobby, string playerId)
        {
            if (lobby.Players.Any(p => p.Id == playerId))
                return true;
            return false;
        }
        public static bool IsClientConnected()
        {
            var nm = NetworkManager.Singleton;
            return nm != null && nm.isActiveAndEnabled && nm.IsListening && nm.IsConnectedClient;
        }
    }
}
