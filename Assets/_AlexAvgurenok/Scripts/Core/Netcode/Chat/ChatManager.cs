using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Core
{
    [DefaultExecutionOrder(400)]
    [RequireComponent(typeof(NetworkObject))]
    internal class ChatManager : NetworkBehaviour, IChatService
    {
        // Local-only history; not networked.
        private readonly List<ChatMessage> _messageHistory = new();

        private const int MAX_MESSAGE_LENGTH = 256;
        private const int MAX_HISTORY = 100;
        private const int NICKNAME_RESOLVE_ATTEMPTS = 10;
        private const int NICKNAME_RESOLVE_RETRY_DELAY_MS = 1000;
        private const int LOBBY_SERVICE_WAIT_ATTEMPTS = 4;

        // Raised for the UI (ChatUI subscribes).
        public event Action<ChatMessage> OnMessageReceived;

        private readonly Lazy<IRuntimeRegistry> _runtimeRegistry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Lazy<ILobbyWriteService> _lobbyWrite =
            new(() => ServiceLocator.Resolve<ILobbyWriteService>());
        private readonly Lazy<IPlayerRegistry> _playerRegistry =
            new(() => ServiceLocator.Resolve<IPlayerRegistry>());

        public void SendNewMessage(string text)
        {
            if (!IsSpawned) return;
            if (string.IsNullOrWhiteSpace(text)) return;

            // Client-side trim is UX only; the server validates on its own.
            if (text.Length > MAX_MESSAGE_LENGTH)
                text = text[..MAX_MESSAGE_LENGTH];

            SendMessageServerRpc(new FixedString512Bytes(text));
        }

        public void SendWhisper(ulong targetId, string text)
        {
            if (!IsSpawned) return;
            if (string.IsNullOrWhiteSpace(text)) return;

            if (text.Length > MAX_MESSAGE_LENGTH)
                text = text[..MAX_MESSAGE_LENGTH];

            SendWhisperServerRpc(targetId, new FixedString512Bytes(text));
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void SendMessageServerRpc(FixedString512Bytes text, RpcParams rpcParams = default)
        {
            ulong senderId = rpcParams.Receive.SenderClientId;
            if (text.IsEmpty) return;
            if (text.Length > MAX_MESSAGE_LENGTH) return;
            if (!NetworkManager.ConnectedClients.ContainsKey(senderId)) return;

            SendMessageAsync(text, senderId).Forget();
        }

        private async UniTask SendMessageAsync(FixedString512Bytes text, ulong senderId)
        {
            string senderName = await TryResolveNickname(senderId);
            if (string.IsNullOrWhiteSpace(senderName))
            {
                Debug.LogWarning($"[{nameof(ChatManager)}] Unable to resolve nickname for {senderId} — message dropped.");
                return;
            }

            var message = new ChatMessage
            {
                SenderId = senderId,
                SenderName = new FixedString128Bytes(senderName),
                Text = text,
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            };

            BroadcastMessageClientRpc(message, RpcTarget.Everyone);
        }

        /// <summary>
        /// Polls IPlayerRegistry until the sender resolves, or gives up.
        /// A single CTS bounds the whole retry budget, not each attempt.
        /// </summary>
        private async UniTask<string> TryResolveNickname(ulong senderId)
        {
            using var cts = CTSExtensions.CreateTenSecondsCts();

            try
            {
                for (int i = 0; i < NICKNAME_RESOLVE_ATTEMPTS; i++)
                {
                    await UniTask.WaitUntil(() => _playerRegistry.Value != null && _playerRegistry.Value.IsActive,
                        cancellationToken: cts.Token);

                    if (_playerRegistry.Value.TryResolve(senderId, out var playerInfo))
                    {
                        string senderName = playerInfo.Nickname.ToString();
                        if (!string.IsNullOrWhiteSpace(senderName))
                            return senderName;
                    }

                    await UniTask.Delay(NICKNAME_RESOLVE_RETRY_DELAY_MS, cancellationToken: cts.Token);
                }
            }
            catch (OperationCanceledException)
            {
                // Expected on timeout — falls through to the warning below, not an error.
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[{nameof(ChatManager)}] Error while resolving nickname for {senderId}: {ex.Message}");
            }

            Debug.LogWarning($"[{nameof(ChatManager)}] Gave up resolving nickname for {senderId} after {NICKNAME_RESOLVE_ATTEMPTS} attempts.");
            return default;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void SendWhisperServerRpc(ulong targetId, FixedString512Bytes text, RpcParams rpcParams = default)
        {
            ulong senderId = rpcParams.Receive.SenderClientId;
            if (text.IsEmpty) return;
            if (text.Length > MAX_MESSAGE_LENGTH) return;
            if (!NetworkManager.ConnectedClients.ContainsKey(senderId)) return;
            if (!NetworkManager.ConnectedClients.ContainsKey(targetId)) return;

            SendWhisperAsync(senderId, targetId, text).Forget();
        }

        private async UniTask SendWhisperAsync(ulong senderId, ulong targetId, FixedString512Bytes text)
        {
            string senderName = await TryResolveNickname(senderId);
            if (string.IsNullOrWhiteSpace(senderName))
            {
                Debug.LogWarning($"[{nameof(ChatManager)}] Unable to resolve nickname for {senderId} — whisper dropped.");
                return;
            }

            var message = new ChatMessage
            {
                SenderId = senderId,
                SenderName = new FixedString128Bytes($"[Whisper] {senderName}"),
                Text = text,
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            };

            ulong[] clientIds = { senderId, targetId };
            BroadcastMessageClientRpc(message, RpcTarget.Group(clientIds, RpcTargetUse.Temp));
        }

        // Server-only: otherwise any client could broadcast with a spoofed SenderId/SenderName
        // (including "System"), bypassing SendMessageServerRpc validation.
        [Rpc(SendTo.ClientsAndHost, AllowTargetOverride = true, InvokePermission = RpcInvokePermission.Server)]
        private void BroadcastMessageClientRpc(ChatMessage message, RpcParams rpcParams)
        {
            _messageHistory.Add(message);
            if (_messageHistory.Count > MAX_HISTORY)
                _messageHistory.RemoveAt(0);

            OnMessageReceived?.Invoke(message);
        }

        public override void OnNetworkSpawn()
        {
            _runtimeRegistry.Value.Register(this);

            if (IsServer)
            {
                NetworkManager.OnClientConnectedCallback += SendHistoryToNewClient;
                NetworkManager.OnClientConnectedCallback += HandleJoinGame;
                NetworkManager.OnClientDisconnectCallback += HandleLeaveGame;
            }

            base.OnNetworkSpawn();
        }

        public override void OnNetworkDespawn()
        {
            _runtimeRegistry.Value.Unregister(this);

            if (IsServer)
            {
                NetworkManager.OnClientConnectedCallback -= SendHistoryToNewClient;
                NetworkManager.OnClientConnectedCallback -= HandleJoinGame;
                NetworkManager.OnClientDisconnectCallback -= HandleLeaveGame;
            }

            _messageHistory.Clear();
            base.OnNetworkDespawn();
        }

        private void HandleJoinGame(ulong clientId) => SendJoinLeaveMessageAsync(clientId, "Joined the crew").Forget();
        private void HandleLeaveGame(ulong clientId) => SendJoinLeaveMessageAsync(clientId, "Left the crew").Forget();

        /// <summary>
        /// Best-effort system announcement — chat is a non-essential lobby feature, so this
        /// never blocks anything else. Waits briefly for ILobbyWriteService, resolves a
        /// nickname (falling back to a generic label), then posts. Any failure just means
        /// no announcement — Lobby flow doesn't depend on this succeeding.
        /// </summary>
        private async UniTask SendJoinLeaveMessageAsync(ulong clientId, string suffix)
        {
            if (!await WaitForLobbyServiceAsync()) return;
            if (!IsSpawned) return;

            string senderName = await TryResolveNickname(clientId);
            string nick = senderName ?? $"Employee_{clientId}";

            if (!IsSpawned) return;
            SendSystemMessage($"«{nick}» — {suffix}");
        }

        private async UniTask<bool> WaitForLobbyServiceAsync()
        {
            for (int i = 0; i < LOBBY_SERVICE_WAIT_ATTEMPTS; i++)
            {
                if (_lobbyWrite.Value.LobbyUpdateService != null) return true;
                await UniTask.Delay(TimeSpan.FromSeconds(1), true, PlayerLoopTiming.Update);
            }

            return _lobbyWrite.Value.LobbyUpdateService != null;
        }

        private void SendHistoryToNewClient(ulong clientId)
        {
            // The host already has its own history.
            if (clientId == NetworkManager.ServerClientId) return;

            foreach (var message in _messageHistory)
                SendHistoryMessageClientRpc(message, RpcTarget.Single(clientId, RpcTargetUse.Temp));
        }

        [Rpc(SendTo.Everyone, AllowTargetOverride = true, InvokePermission = RpcInvokePermission.Server)]
        private void SendHistoryMessageClientRpc(ChatMessage message, RpcParams rpcParams = default)
        {
            // Avoid duplicates (e.g. on the host).
            if (_messageHistory.Contains(message)) return;

            _messageHistory.Add(message);
            OnMessageReceived?.Invoke(message);
        }

        // Used by the UI to populate itself on open.
        public IReadOnlyList<ChatMessage> GetHistory() => _messageHistory;

        /// <summary>Synchronous — no async work here, so no UniTaskVoid/Forget ceremony needed at call sites.</summary>
        public void SendSystemMessage(string text)
        {
            if (!IsSpawned) return;
            if (!IsServer) return; // only the server sends system messages

            var message = new ChatMessage
            {
                SenderId = ulong.MaxValue, // reserved id for system messages
                SenderName = new FixedString128Bytes("System"),
                Text = new FixedString512Bytes(text),
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            };

            BroadcastMessageClientRpc(message, RpcTarget.Everyone);
        }
    }
}