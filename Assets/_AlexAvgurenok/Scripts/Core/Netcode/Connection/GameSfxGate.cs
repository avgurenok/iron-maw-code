using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Avgurenok.API;
using Cysharp.Threading.Tasks;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Avgurenok.Core
{
    /// <summary>
    /// Host gate before Game: game SFX live in an Addressable bank each machine downloads at boot (GameSfxBankLoader),
    /// and Game components cache clips at init, so the host loads Game only once its own bank AND every connected
    /// client's bank are settled. Players do not exist in the menu, so clients report with an NGO named message
    /// (client -> server, 1 bool): on connect, on every change, and as a heartbeat. A client that gave up downloading
    /// still reports settled (it plays without game SFX). Clients that disconnect drop out of the wait; a hard cap
    /// keeps a silent client (backgrounded tab, old build) from holding the run forever.
    /// Owned by NetworkSceneTransitioner.
    /// </summary>
    internal sealed class GameSfxGate : IDisposable
    {
        private const string MessageName = "IronMaw.GameSfxReady";
        private const int PollMs = 250;
        private const float HeartbeatSeconds = 2f;
        private const float HostCapSeconds = 90f;

        private readonly Dictionary<ulong, bool> _clientSettled = new();
        private readonly CancellationTokenSource _lifetime = new();

        private CustomMessagingManager _handlerOn;
        private CustomMessagingManager _reportingOn;
        private float _connectedAt;
        private bool _lastSent;
        private float _lastSentAt;

        public GameSfxGate() => ReportLoopAsync(_lifetime.Token).Forget();

        public void Dispose()
        {
            _lifetime.Cancel();
            _lifetime.Dispose();
            if (_handlerOn != null) _handlerOn.UnregisterNamedMessageHandler(MessageName);
            _handlerOn = null;
        }

        /// <summary>Server start (and every later poll): registers the handler on this session's messaging manager.</summary>
        public void EnsureServerHandler(NetworkManager nm)
        {
            if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;
            if (ReferenceEquals(nm.CustomMessagingManager, _handlerOn)) return;
            _clientSettled.Clear();
            nm.CustomMessagingManager.RegisterNamedMessageHandler(MessageName, OnClientReport);
            _handlerOn = nm.CustomMessagingManager;
        }

        /// <summary>
        /// Host: completes when the local bank and every connected client's bank are settled (true), or at the cap (true,
        /// error logged). False = the session ended while waiting. Throws OperationCanceledException on ct.
        /// </summary>
        public async UniTask<bool> WaitAllSettledAsync(NetworkManager nm, CancellationToken ct)
        {
            float startedAt = Time.realtimeSinceStartup;
            bool logged = false;
            var pending = new List<ulong>();
            while (true)
            {
                if (nm == null || !nm.IsListening || !nm.IsServer) return false;
                EnsureServerHandler(nm);

                bool localSettled = IsLocalSettled();
                pending.Clear();
                foreach (ulong id in nm.ConnectedClientsIds)
                    if (id != nm.LocalClientId && !(_clientSettled.TryGetValue(id, out bool settled) && settled))
                        pending.Add(id);

                float waited = Time.realtimeSinceStartup - startedAt;
                if (localSettled && pending.Count == 0)
                {
                    if (logged) Debug.Log($"[GameSfxGate] Every machine has its game SFX bank after {waited:0.0}s: loading Game.");
                    return true;
                }
                if (waited >= HostCapSeconds)
                {
                    Debug.LogError($"[GameSfxGate] Loading Game after {HostCapSeconds:0}s without every game SFX bank: " +
                                   $"{Describe(localSettled, pending)}. Those machines miss game SFX cached at init.");
                    return true;
                }
                if (!logged)
                {
                    logged = true;
                    Debug.Log($"[GameSfxGate] Waiting for game SFX banks before Game: {Describe(localSettled, pending)}.");
                }
                await UniTask.Delay(100, ignoreTimeScale: true, cancellationToken: ct);
            }
        }

        private static string Describe(bool localSettled, List<ulong> pending)
        {
            var b = new StringBuilder();
            b.Append("host ").Append(localSettled ? "ready" : "loading");
            b.Append(", clients not ready [").Append(string.Join(", ", pending)).Append(']');
            return b.ToString();
        }

        private static bool IsLocalSettled() =>
            ServiceLocator.TryResolve(out IAudioReadService audio) && audio.IsGameSfxSettled;

        private void OnClientReport(ulong senderId, FastBufferReader reader)
        {
            if (!reader.TryBeginRead(1))
            {
                Debug.LogError($"[GameSfxGate] Malformed report from client {senderId}.");
                return;
            }
            reader.ReadValueSafe(out bool settled);
            bool changed = !_clientSettled.TryGetValue(senderId, out bool old) || old != settled;
            _clientSettled[senderId] = settled;
            if (changed) Debug.Log($"[GameSfxGate] Client {senderId}: game SFX bank {(settled ? "ready" : "not ready")}.");
        }

        // Pure clients: report the local state on connect, on change and every HeartbeatSeconds while in the menu.
        private async UniTaskVoid ReportLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                await UniTask.Delay(PollMs, ignoreTimeScale: true, cancellationToken: ct).SuppressCancellationThrow();
                if (ct.IsCancellationRequested) return;
                try
                {
                    Tick();
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }
        }

        private void Tick()
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsListening) { _reportingOn = null; return; }
            if (nm.IsServer) { EnsureServerHandler(nm); return; }
            if (!nm.IsConnectedClient || nm.CustomMessagingManager == null) { _reportingOn = null; return; }

            bool newSession = !ReferenceEquals(nm.CustomMessagingManager, _reportingOn);
            if (newSession)
            {
                _reportingOn = nm.CustomMessagingManager;
                _connectedAt = Time.realtimeSinceStartup;
            }

            // Game loaded: nobody waits for the report any more.
            if (!newSession && SceneManager.GetSceneByName(ScenesKeys.Game).isLoaded) return;

            float delay = DevLaunchSettingsSO.Active != null ? DevLaunchSettingsSO.Active.ClientSfxBankDelay : 0f;
            bool settled = IsLocalSettled() && Time.realtimeSinceStartup - _connectedAt >= delay;
            float now = Time.realtimeSinceStartup;
            if (!newSession && settled == _lastSent && now - _lastSentAt < HeartbeatSeconds) return;

            using var writer = new FastBufferWriter(1, Allocator.Temp);
            writer.WriteValueSafe(settled);
            nm.CustomMessagingManager.SendNamedMessage(MessageName, NetworkManager.ServerClientId, writer, NetworkDelivery.Reliable);
            if (newSession || settled != _lastSent)
                Debug.Log($"[GameSfxGate] Reported game SFX bank {(settled ? "ready" : "not ready")} to the host" +
                          (delay > 0f && !settled ? $" (dev delay {delay:0.#}s)." : "."));
            _lastSent = settled;
            _lastSentAt = now;
        }
    }
}
