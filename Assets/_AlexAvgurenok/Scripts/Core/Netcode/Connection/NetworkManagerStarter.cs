using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Unity.Networking.Transport.Relay;
using Unity.Services.Relay.Models;
using UnityEngine;

namespace Avgurenok.Core
{
    public class NetworkManagerStarter : INetworkManagerStarter
    {
        /// <summary>
        /// Relay protocol per platform. Browsers have no raw UDP, so web uses WSS; desktop tries DTLS
        /// first and falls back to WSS (TCP 443 gets through VPNs that break UDP). Relay mixes protocols
        /// within one session, so web/desktop crossplay works either way.
        /// UNITY_WEBGL is also true in the Editor with the WebGL build target; WSS only there too
        /// (ToRelayServerData rejects "dtls" in that mode).
        /// </summary>
#if UNITY_WEBGL
        private static readonly string[] RELAY_PROTOCOLS = { "wss" };
#else
        private static readonly string[] RELAY_PROTOCOLS = { "dtls", "wss" };
#endif

        /// <summary>
        /// Frames UTP gets to apply relay data before StartHost/StartClient.
        /// </summary>
        private const int FRAMES_BEFORE_START = 5;

        /// <summary>
        /// Frames to wait after Shutdown() before retrying, so UTP can close its sockets.
        /// </summary>
        private const int FRAMES_AFTER_SHUTDOWN = 8;

        /// <summary>
        /// Client connect attempts before giving up. Protocols rotate (desktop: DTLS, WSS, DTLS).
        /// </summary>
        private const int MAX_CLIENT_CONNECT_ATTEMPTS = 3;

        /// <summary>
        /// Per-attempt client connect timeout. A live host accepts within seconds; the rest is headroom
        /// for scene sync, while keeping a dead host from hanging the loading screen for minutes.
        /// </summary>
        private static readonly TimeSpan CLIENT_CONNECT_TIMEOUT_PER_ATTEMPT = TimeSpan.FromSeconds(25);

        /// <summary>
        /// Base retry delay; grows linearly with the attempt number.
        /// </summary>
        private static readonly TimeSpan RETRY_BACKOFF_STEP = TimeSpan.FromSeconds(2);

        /// <summary>
        /// Interval between BIND messages to Relay. UTP sends BIND at most once per ConnectTimeoutMS, and Relay
        /// closes a WSS connection with no BIND within a few seconds, so large values (e.g. 10000) never bind.
        /// Set from code so an Inspector edit can't reintroduce the problem.
        /// </summary>
        private const int RELAY_CONNECT_TIMEOUT_MS = 1000;

        /// <summary>
        /// Total connect window = RELAY_CONNECT_TIMEOUT_MS x this (60 s). Must exceed
        /// CLIENT_CONNECT_TIMEOUT_PER_ATTEMPT, or UTP gives up before we do.
        /// </summary>
        private const int RELAY_MAX_CONNECT_ATTEMPTS = 60;

        /// <summary>
        /// How long the host waits for Relay BIND after StartHost. StartHost() returns true immediately, so
        /// without this a host with no Relay looks healthy until UTP gives up mid-game. One attempt per
        /// protocol; after that LobbyGenerator tries a new allocation in the next region.
        /// </summary>
        private static readonly TimeSpan HOST_RELAY_BIND_TIMEOUT = TimeSpan.FromSeconds(12);

        private bool _isStarting = false;

        // Contract for all Start* methods: if one throws (error, timeout, cancellation), NetworkManager is shut down.

        public async UniTask<ulong> StartHostWithAllocationAsync(Allocation allocation, CancellationToken ct = default)
        {
            Debug.Log($"[{nameof(NetworkManagerStarter)}] Starting Host With Allocation...");
            if (allocation == null)
                throw new ArgumentNullException(nameof(allocation));

            BeginStart();
            try
            {
                Exception lastException = null;
                int attempts = RELAY_PROTOCOLS.Length;

                for (int attempt = 1; attempt <= attempts; attempt++)
                {
                    bool isLast = attempt == attempts;
                    string protocol = RELAY_PROTOCOLS[attempt - 1];
                    try
                    {
                        if (!TryBuildRelayData(allocation, protocol, out RelayServerData relayData))
                            throw new InvalidOperationException($"[NMS] Allocation has no '{protocol}' endpoint.");

                        await EnsureNetworkManagerStoppedAsync(ct);
                        ApplyRelayData(relayData, protocol);
                        await WaitFramesAsync(FRAMES_BEFORE_START, ct);

                        if (!NetworkManager.Singleton.StartHost())
                            throw new InvalidOperationException("[NMS] NetworkManager.StartHost() returned false.");

                        await WaitForHostRelayBindAsync(HOST_RELAY_BIND_TIMEOUT, attempt, protocol, ct);

                        ulong hostClientId = NetworkManager.Singleton.LocalClientId;
                        Debug.Log($"[NMS] Host started via '{protocol}' (attempt {attempt}/{attempts}). LocalClientId={hostClientId}");
                        return hostClientId;
                    }
                    catch (OperationCanceledException)
                    {
                        await ShutdownNetworkManagerAsync();
                        throw;
                    }
                    catch (Exception ex)
                    {
                        lastException = ex;
                        Debug.LogWarning($"[NMS] Host: attempt {attempt}/{attempts} via '{protocol}' failed: {ex.Message}");

                        // Shut down on the last attempt too, or a Relay-less host lingers and dies later.
                        await ShutdownNetworkManagerAsync();
                        if (!isLast)
                            await WaitBackoffAsync(attempt, ct);
                    }
                }

                throw lastException ?? new InvalidOperationException("[NMS] StartHost failed after all attempts.");
            }
            finally
            {
                _isStarting = false;
            }
        }

        public async UniTask<ulong> StartClientWithAllocationAsync(JoinAllocation allocation, CancellationToken ct = default)
        {
            Debug.Log($"[{nameof(NetworkManagerStarter)}] Starting Client With Allocation...");
            if (allocation == null)
                throw new ArgumentNullException(nameof(allocation));

            BeginStart();
            try
            {
                Exception lastException = null;

                for (int attempt = 1; attempt <= MAX_CLIENT_CONNECT_ATTEMPTS; attempt++)
                {
                    bool isLast = attempt == MAX_CLIENT_CONNECT_ATTEMPTS;
                    string protocol = RELAY_PROTOCOLS[(attempt - 1) % RELAY_PROTOCOLS.Length];
                    try
                    {
                        if (!TryBuildRelayData(allocation, protocol, out RelayServerData relayData))
                            throw new InvalidOperationException($"[NMS] JoinAllocation has no '{protocol}' endpoint.");

                        return await TryStartClientAsync(relayData, protocol, CLIENT_CONNECT_TIMEOUT_PER_ATTEMPT, attempt, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        await ShutdownNetworkManagerAsync();
                        throw;
                    }
                    catch (Exception ex)
                    {
                        lastException = ex;
                        Debug.LogWarning($"[NMS] Client: attempt {attempt}/{MAX_CLIENT_CONNECT_ATTEMPTS} via '{protocol}' failed ({ex.GetType().Name}: {ex.Message}).");

                        // Shut down on the last attempt too, or a half-alive client keeps reconnecting in the background.
                        await ShutdownNetworkManagerAsync();
                        if (!isLast)
                            await WaitBackoffAsync(attempt, ct);
                    }
                }

                throw lastException ?? new InvalidOperationException("[NMS] StartClient failed after all attempts.");
            }
            finally
            {
                _isStarting = false;
            }
        }

        /// <summary>
        /// Dev-only offline host: plain UnityTransport on loopback, no Relay or UGS. SetConnectionData switches
        /// the transport back to ProtocolType.UnityTransport even after relay data was applied this Play session.
        /// </summary>
        public async UniTask<ulong> StartOfflineHostAsync(ushort port, CancellationToken ct = default)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            await UniTask.CompletedTask;
            throw new NotSupportedException("[NMS] Offline host is not supported in WebGL: the browser cannot listen on a socket.");
#else
            Debug.Log($"[{nameof(NetworkManagerStarter)}] Starting OFFLINE Host on 127.0.0.1:{port} (no Relay, no UGS)...");
            BeginStart();
            try
            {
                await EnsureNetworkManagerStoppedAsync(ct);

                var utp = NetworkManager.Singleton.GetComponent<UnityTransport>();
                if (utp == null)
                    throw new InvalidOperationException("[NMS] UnityTransport component not found on NetworkManager.");

                utp.UseWebSockets = false;
                utp.UseEncryption = false;
                utp.SetConnectionData(forceOverrideCommandLineArgs: false, "127.0.0.1", port, "127.0.0.1");
                await WaitFramesAsync(FRAMES_BEFORE_START, ct);

                if (!NetworkManager.Singleton.StartHost())
                    throw new InvalidOperationException($"[NMS] Offline StartHost() returned false (port {port} busy?).");

                ulong hostClientId = NetworkManager.Singleton.LocalClientId;
                Debug.Log($"[NMS] OFFLINE Host started. LocalClientId={hostClientId}");
                return hostClientId;
            }
            catch
            {
                await ShutdownNetworkManagerAsync();
                throw;
            }
            finally
            {
                _isStarting = false;
            }
#endif
        }

        /// <summary>
        /// Dev-only (MPPM loopback crew): plain UnityTransport client to an offline host on 127.0.0.1. No Relay, so the
        /// link is clean and reproducible; latency comes only from the Network Simulator (AgentScripts/NetLag.cs).
        /// </summary>
        public async UniTask<ulong> StartLoopbackClientAsync(ushort port, CancellationToken ct = default)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            await UniTask.CompletedTask;
            throw new NotSupportedException("[NMS] Loopback client is not supported in WebGL.");
#else
            Debug.Log($"[{nameof(NetworkManagerStarter)}] Starting LOOPBACK client to 127.0.0.1:{port} (no Relay, no UGS)...");
            BeginStart();
            try
            {
                await EnsureNetworkManagerStoppedAsync(ct);

                var utp = NetworkManager.Singleton.GetComponent<UnityTransport>();
                if (utp == null)
                    throw new InvalidOperationException("[NMS] UnityTransport component not found on NetworkManager.");

                utp.UseWebSockets = false;
                utp.UseEncryption = false;
                utp.SetConnectionData(forceOverrideCommandLineArgs: false, "127.0.0.1", port);
                await WaitFramesAsync(FRAMES_BEFORE_START, ct);
                return await AwaitClientConnectAsync("loopback", CLIENT_CONNECT_TIMEOUT_PER_ATTEMPT, 1, ct);
            }
            catch
            {
                await ShutdownNetworkManagerAsync();
                throw;
            }
            finally
            {
                _isStarting = false;
            }
#endif
        }

        private async UniTask<ulong> TryStartClientAsync(
            RelayServerData relayData,
            string protocol,
            TimeSpan timeout,
            int attempt,
            CancellationToken ct)
        {
            await EnsureNetworkManagerStoppedAsync(ct);
            ApplyRelayData(relayData, protocol);
            await WaitFramesAsync(FRAMES_BEFORE_START, ct);
            return await AwaitClientConnectAsync(protocol, timeout, attempt, ct);
        }

        // StartClient + wait for OnClientConnected; own timeout -> TimeoutException, external cancel -> cancellation.
        private async UniTask<ulong> AwaitClientConnectAsync(string protocol, TimeSpan timeout, int attempt, CancellationToken ct)
        {
            using var cts = CTSExtensions.CreateTimeoutCts(timeout, ct);
            var tcs = new UniTaskCompletionSource<ulong>();

            void OnConnected(ulong clientId)
            {
                Debug.Log($"[NMS] OnClientConnected via '{protocol}' (attempt {attempt}): clientId={clientId}");
                tcs.TrySetResult(clientId);
            }

            void OnDisconnected(ulong clientId)
            {
                tcs.TrySetException(new InvalidOperationException(
                    $"[NMS] Client disconnected before connecting via '{protocol}' (attempt {attempt}). clientId={clientId}"));
            }

            var nm = NetworkManager.Singleton;
            nm.OnClientConnectedCallback += OnConnected;
            nm.OnClientDisconnectCallback += OnDisconnected;

            try
            {
                if (!nm.StartClient())
                    throw new InvalidOperationException(
                        $"[NMS] NetworkManager.StartClient() returned false (attempt {attempt}).");

                // External cancel -> OperationCanceledException (no retry); own timeout -> TimeoutException (retried).
                using var registration = cts.Token.Register(() =>
                {
                    if (ct.IsCancellationRequested)
                        tcs.TrySetCanceled(ct);
                    else
                        tcs.TrySetException(new TimeoutException(
                            $"[NMS] Client did not connect within {timeout.TotalSeconds}s via '{protocol}' (attempt {attempt})."));
                });

                ulong realClientId = await tcs.Task;
                Debug.Log($"[NMS] Client connected via '{protocol}' (attempt {attempt}). RealClientId={realClientId}");
                return realClientId;
            }
            finally
            {
                nm.OnClientConnectedCallback -= OnConnected;
                nm.OnClientDisconnectCallback -= OnDisconnected;
            }
        }

        private static bool TryBuildRelayData(Allocation allocation, string protocol, out RelayServerData data)
        {
            try
            {
                data = allocation.ToRelayServerData(protocol);
                return true;
            }
            catch (ArgumentException ex)
            {
                Debug.LogWarning($"[NMS] Allocation has no endpoint for '{protocol}': {ex.Message}");
                data = default;
                return false;
            }
        }

        private static bool TryBuildRelayData(JoinAllocation allocation, string protocol, out RelayServerData data)
        {
            try
            {
                data = allocation.ToRelayServerData(protocol);
                return true;
            }
            catch (ArgumentException ex)
            {
                Debug.LogWarning($"[NMS] JoinAllocation has no endpoint for '{protocol}': {ex.Message}");
                data = default;
                return false;
            }
        }

        /// <summary>
        /// Applies relay data to UnityTransport. UseWebSockets must match the protocol (wss = true), and is set
        /// here rather than in the Inspector because one Persistent NetworkManager serves desktop and web builds.
        /// </summary>
        private static void ApplyRelayData(RelayServerData relayData, string protocol)
        {
            var utp = NetworkManager.Singleton.GetComponent<UnityTransport>();
            if (utp == null)
                throw new InvalidOperationException(
                    "[NMS] UnityTransport component not found on NetworkManager.");

            utp.UseWebSockets = protocol == "wss";
            utp.ConnectTimeoutMS = RELAY_CONNECT_TIMEOUT_MS;
            utp.MaxConnectAttempts = RELAY_MAX_CONNECT_ATTEMPTS;
            utp.SetRelayServerData(relayData);
            Debug.Log($"[NMS] Relay applied. Protocol='{protocol}', Endpoint={relayData.Endpoint}");
        }

        /// <summary>
        /// Waits for the host driver to get Relay's BIND reply. Throws on invalid allocation, NM stop,
        /// or timeout; the outer retry loop recreates the driver.
        /// </summary>
        private static async UniTask WaitForHostRelayBindAsync(TimeSpan timeout, int attempt, string protocol, CancellationToken ct)
        {
            float deadline = Time.realtimeSinceStartup + (float)timeout.TotalSeconds;
            float startedAt = Time.realtimeSinceStartup;

            while (true)
            {
                var nm = NetworkManager.Singleton;
                if (nm == null || !nm.IsListening || nm.ShutdownInProgress)
                    throw new InvalidOperationException($"[NMS] NetworkManager stopped while waiting for Relay BIND (attempt {attempt}).");

                var status = GetRelayStatus(nm.GetComponent<UnityTransport>());

                if (status == RelayConnectionStatus.Established)
                {
                    Debug.Log($"[NMS] Relay BIND confirmed in {Time.realtimeSinceStartup - startedAt:F1}s (attempt {attempt}).");
                    return;
                }

                if (status == RelayConnectionStatus.AllocationInvalid)
                    throw new InvalidOperationException($"[NMS] Relay reports the allocation as invalid (attempt {attempt}).");

                if (Time.realtimeSinceStartup >= deadline)
                    throw new TimeoutException($"[NMS] Relay did not answer BIND within {timeout.TotalSeconds}s via '{protocol}' (attempt {attempt}).");

                await UniTask.Yield(PlayerLoopTiming.Update, ct);
            }
        }

        /// <summary>
        /// Separate sync method: GetNetworkDriver() returns a ref, which async methods can't hold.
        /// </summary>
        private static RelayConnectionStatus GetRelayStatus(UnityTransport utp)
        {
            ref var driver = ref utp.GetNetworkDriver();
            return driver.IsCreated ? driver.GetRelayConnectionStatus() : RelayConnectionStatus.NotEstablished;
        }

        /// <summary>
        /// Shuts NetworkManager down and waits for UTP to release sockets. Intentionally takes no token:
        /// cleanup after cancellation must run to completion.
        /// </summary>
        private static async UniTask ShutdownNetworkManagerAsync()
        {
            try
            {
                var nm = NetworkManager.Singleton;
                if (nm != null && (nm.IsListening || nm.IsClient || nm.IsHost))
                {
                    nm.Shutdown();
                    Debug.Log("[NMS] NetworkManager shut down.");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[NMS] Shutdown warning (non-fatal): {ex.Message}");
            }

            await WaitFramesAsync(FRAMES_AFTER_SHUTDOWN, CancellationToken.None);
        }

        /// <summary>
        /// StartHost/StartClient return false on a NetworkManager that is still listening or shutting down
        /// (e.g. quick re-Create after Leave), so finish the shutdown and wait for it.
        /// </summary>
        private static async UniTask EnsureNetworkManagerStoppedAsync(CancellationToken ct)
        {
            var nm = NetworkManager.Singleton;
            if (nm == null)
                throw new InvalidOperationException("[NMS] NetworkManager.Singleton is null.");

            if (!nm.IsListening && !nm.ShutdownInProgress)
                return;

            Debug.LogWarning("[NMS] NetworkManager is still running from a previous session — shutting it down before start.");
            if (nm.IsListening && !nm.ShutdownInProgress)
                nm.Shutdown();

            await UniTask.WaitUntil(() => !nm.ShutdownInProgress && !nm.IsListening, PlayerLoopTiming.Update, ct);
            await WaitFramesAsync(FRAMES_AFTER_SHUTDOWN, ct);
        }

        private void BeginStart()
        {
            if (_isStarting)
                throw new InvalidOperationException($"[{nameof(NetworkManagerStarter)}] The method is currently executing. It cannot be called before it has completed.");
            _isStarting = true;
        }

        private static async UniTask WaitFramesAsync(int frames, CancellationToken ct)
        {
            for (int i = 0; i < frames; i++)
                await UniTask.Yield(PlayerLoopTiming.EarlyUpdate, ct);
        }

        /// <summary>
        /// Linear backoff. Uses realtime because delta-time delays stretch in a hidden browser tab.
        /// </summary>
        private static UniTask WaitBackoffAsync(int attemptJustFailed, CancellationToken ct)
        {
            var delay = TimeSpan.FromTicks(RETRY_BACKOFF_STEP.Ticks * attemptJustFailed);
            return UniTask.Delay(delay, DelayType.Realtime, PlayerLoopTiming.Update, ct);
        }
    }
}
