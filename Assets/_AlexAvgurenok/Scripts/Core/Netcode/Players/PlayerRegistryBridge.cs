using Avgurenok.API;
using Unity.Netcode;
using Unity.Services.Lobbies.Models;
using UnityEngine;
using Unity.Collections;

namespace Avgurenok.Core
{
    /// <summary>
    /// Host-only bridge that copies Lobby data (Nickname, ColorIndex, IsReady) from
    /// LobbyEventInterpreter events into PlayerRegistry. NGO data (ClientId, IsConnected) is owned
    /// by the NGO layer and never touched here. Idempotent.
    /// </summary>
    internal sealed class PlayerRegistryBridge : System.IDisposable
    {
        private readonly ILobbyEventInterpreter _interpreter;
        private readonly IPlayerRegistry _playerRegistry;
        private bool _disposed;

        internal PlayerRegistryBridge(ILobbyEventInterpreter interpreter, IPlayerRegistry playerRegistry)
        {
            _interpreter = interpreter
                ?? throw new System.ArgumentNullException(nameof(interpreter));
            _playerRegistry = playerRegistry
                ?? throw new System.ArgumentNullException(nameof(playerRegistry));

            _interpreter.OnPlayerJoined += Server_HandlePlayerJoined;
            _interpreter.OnPlayerDataChanged += Server_HandlePlayerDataChanged;
            _interpreter.OnPlayerLeft += Server_HandlePlayerLeft;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _interpreter.OnPlayerJoined -= Server_HandlePlayerJoined;
            _interpreter.OnPlayerDataChanged -= Server_HandlePlayerDataChanged;
            _interpreter.OnPlayerLeft -= Server_HandlePlayerLeft;
        }

        public void ForceUpdatePlayerRegistry(Lobby lobby, Player player)
        {
            Server_HandlePlayerDataChanged(lobby, player);
        }

        /// <summary>
        /// Registers Lobby data. ClientId stays 0 until the client calls AnnounceIdentityServerRpc.
        /// </summary>
        private void Server_HandlePlayerJoined(Lobby lobby, Player player)
        {
            if (!IsServer()) return;

            var info = BuildPlayerInfo(player);
            _playerRegistry.Server_UpdateLobbyData(info);

            Debug.Log($"[LobbyRegistryBridge] Joined: {player.Id} nick={info.Nickname}");
        }

        /// <summary>
        /// Updates Lobby data only; ClientId and IsConnected live in the NGO layer.
        /// </summary>
        private void Server_HandlePlayerDataChanged(Lobby lobby, Player player)
        {
            if (!IsServer()) return;

            var info = BuildPlayerInfo(player);
            _playerRegistry.Server_UpdateLobbyData(info);

            Debug.Log($"[LobbyRegistryBridge] DataChanged: {player.Id} nick={info.Nickname} color={info.ColorIndex} ready={info.IsReady}");
        }

        /// <summary>
        /// Marks the player disconnected but keeps the entry for a reconnect or timeout.
        /// ClientId is resolved from the registry because the Lobby no longer has it.
        /// </summary>
        private void Server_HandlePlayerLeft(Lobby lobby, string playerId)
        {
            if (!IsServer()) return;

            if (!_playerRegistry.TryResolve(playerId, out PlayerInfo info))
            {
                Debug.LogWarning($"[LobbyRegistryBridge] OnPlayerLeft: {playerId} not found in Registry.");
                return;
            }

            _playerRegistry.Server_SetConnected(info.ClientId, false);

            Debug.Log($"[LobbyRegistryBridge] Left: {playerId} clientId={info.ClientId} marked disconnected.");
        }

        /// <summary>
        /// Builds PlayerInfo from Lobby data only; the registry fills the NGO fields itself.
        /// </summary>
        private static PlayerInfo BuildPlayerInfo(Player player)
        {
            var data = player.Data;

            string nickname = "Unknown";

            if (data != null && data.TryGetValue(Keys.Nickname, out var nicknameEntry))
            {
                nickname = nicknameEntry.Value;
                if (string.IsNullOrWhiteSpace(nickname))
                    Debug.LogWarning($"[LobbyRegistryBridge] Nickname is empty for player {player.Id}");
            }
            else
            {
                Debug.LogWarning($"[LobbyRegistryBridge] No Nickname key in player.Data for {player.Id}. Keys: {(data == null ? "null" : string.Join(", ", data.Keys))}");
            }

            byte colorIndex = 0;
            if (data != null
                && data.TryGetValue(Keys.ColorIndex, out var colorEntry)
                && byte.TryParse(colorEntry.Value, out var parsedColor))
            {
                colorIndex = parsedColor;
            }

            bool isReady = false;
            if (data != null
                && data.TryGetValue(Keys.IsReady, out var readyEntry)
                && bool.TryParse(readyEntry.Value, out var parsedReady))
            {
                isReady = parsedReady;
            }

            int best = 0;
            bool hasBest = data != null
                && data.TryGetValue(Keys.BestMeters, out var bestEntry)
                && int.TryParse(bestEntry.Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out best)
                && best >= 0;

            int hair = 0;
            bool hasHair = data != null
                && data.TryGetValue(Keys.HairColor, out var hairEntry)
                && int.TryParse(hairEntry.Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out hair)
                && hair >= 0 && hair < HairPalette.Count;

            FixedString64Bytes fixedNickname = PlayerInfo.ToFixedNickname(nickname);

            // Non-Latin chars take 2+ bytes and emoji up to 4, so a short-looking name can still be truncated.
            if (fixedNickname.Length < System.Text.Encoding.UTF8.GetByteCount(nickname))
            {
                Debug.LogWarning(
                    $"[LobbyRegistryBridge] Nickname of {player.Id} truncated to {PlayerInfo.NicknameMaxBytes} " +
                    $"UTF-8 bytes: '{nickname}' -> '{fixedNickname}'");
            }

            // ClientId and IsConnected are left unset; the registry keeps them from the existing entry.
            return new PlayerInfo
            {
                LobbyPlayerId = player.Id,
                Nickname = fixedNickname,
                ColorIndex = colorIndex,
                IsReady = isReady,
                BestMeters = hasBest ? best : 0,
                HasBestMeters = hasBest,
                HairColor = (byte)hair,
                HasHairColor = hasHair,
            };
        }

        private static bool IsServer()
            => NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening && NetworkManager.Singleton.IsServer;
    }
}