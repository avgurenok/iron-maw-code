using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using System.Threading.Tasks;
using Unity.Services.Authentication;
using Unity.Services.Lobbies;
using Unity.Services.Lobbies.Models;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// Receives lobby updates via LobbyEvents (primary) with periodic polling as a fallback.
    /// At most one GetLobby request runs at a time, polling is skipped right after an SDK event,
    /// lost subscriptions are retried, and after <see cref="Stop"/> no background task touches
    /// the interpreter (late results are dropped so a stale GetLobby cannot revive a left lobby).
    /// </summary>
    internal sealed class LobbyUpdateService : ILobbyUpdater, IDisposable
    {
        /// <summary>
        /// Fallback polling interval. Lobby Events occasionally drops out, so polling must stay on;
        /// keep it low enough to react quickly but mind Unity's rate limits.
        /// </summary>
        private const float PollIntervalSeconds = 4f;

        /// <summary>Minimum gap after an SDK event before the next poll, to avoid back-to-back requests.</summary>
        private const float EventCooldownSeconds = 2f;

        /// <summary>
        /// Resubscribe delay grows arithmetically (step x consecutive failures) up to the cap, and the
        /// loop never gives up: LobbyEvents matter, polling is only the safety net.
        /// </summary>
        private const float ResubscribeStepSeconds = 3f;
        private const float ResubscribeMaxDelaySeconds = 60f;

        /// <summary><see cref="OnSubscriptionLost"/> fires once per outage after this many consecutive failures.</summary>
        private const int SubscriptionLostAfterFailures = 5;

        // Startup gate: the first subscribe waits for a calm frame rate. A Wire command that is sent during a
        // multi-second stall (scene load, world build) times out while its reply is still in flight, which
        // leaves a half-registered subscription (UnknownCommandReplyException, then Error 23000 on every retry).
        private const int SettleStableFrames = 30;
        private const float SettleMaxFrameSeconds = 0.1f;
        private const float SettleMaxWaitSeconds = 10f;

        /// <summary>Minimum interval between manual <see cref="RequestLobbyRefresh"/> calls (anti-spam).</summary>
        private const float ManualCooldownSeconds = 1f;

        private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(10);

        /// <summary>SubscribeToLobbyEventsAsync can hang forever when the Wire socket TLS handshake fails.</summary>
        private static readonly TimeSpan SubscribeTimeout = TimeSpan.FromSeconds(15);

        private readonly ILobbyEventInterpreter _interpreter;
        private readonly string _lobbyId;
        private PlayerRegistryBridge _registryBridge;

        private ILobbyEvents _lobbyEvents;

        /// <summary>
        /// Service lifetime: created in StartAsync, cancelled in Stop. Deliberately not linked to the
        /// StartAsync token, which only bounds startup.
        /// </summary>
        private CancellationTokenSource _cts;

        private int _isFetching; // 0 = free, 1 = busy (Interlocked)

        /// <summary>Realtime of the last successful update; drives the post-event poll cooldown.</summary>
        private float _lastUpdateTime = float.MinValue;

        private bool _disposed;
        private bool _stopped;

        private float _lastManualRefreshTime = float.MinValue;

        /// <summary>
        /// Raised when lobby data could not be fetched (network, lobby closed, rate limit...).
        /// Subscribers decide how to react.
        /// </summary>
        public event Action<LobbyServiceException> OnFetchFailed;

        /// <summary>
        /// Raised once per outage when the LobbyEvents subscription stays down for
        /// <see cref="SubscriptionLostAfterFailures"/> consecutive attempts. The service keeps retrying afterwards.
        /// </summary>
        public event Action OnSubscriptionLost;

        public event Action<Lobby> AfterSuccessfullUpdate;

        private readonly CompositeDisposable _compositeDisposable = new CompositeDisposable();

        /// <summary>One LobbyEvents subscription attempt; callbacks of stale attempts are ignored.</summary>
        private sealed class Subscription
        {
            public readonly UniTaskCompletionSource Lost = new UniTaskCompletionSource();
            public LobbyEventConnectionState LastState = LobbyEventConnectionState.Unknown;
            public bool Established;
        }

        // Main-thread only (Wire callbacks and PlayerLoop), so plain fields suffice.
        private Subscription _current;
        private LobbyEventConnectionState _lastWireState = LobbyEventConnectionState.Unknown;

        internal LobbyUpdateService(ILobbyEventInterpreter interpreter, Lobby lobby, string lobbyId)
        {
            _interpreter = interpreter
                ?? throw new ArgumentNullException(nameof(interpreter));

            if (string.IsNullOrWhiteSpace(lobbyId))
                throw new ArgumentException("lobbyId cannot be null or empty.", nameof(lobbyId));

            if (ServiceLocator.TryResolve(out IPlayerRegistry playerRegistry))
            {
                _registryBridge = new(_interpreter, playerRegistry);
                Debug.Log($"[{nameof(LobbyUpdateService)}] PlayerRegistry found at construction, bridge created.");
            }

            var runtimeRegistry = ServiceLocator.Resolve<IRuntimeRegistry>();
            _compositeDisposable.Add(runtimeRegistry.Subscribe<IPlayerRegistry>(Attach,Detach));

            _interpreter.Setup(lobby);

            _lobbyId = lobbyId;
            AfterSuccessfullUpdate?.Invoke(lobby);

            void Attach(IPlayerRegistry playerRegistry)
            {
                _registryBridge ??= new(_interpreter, playerRegistry);
                Debug.Log($"[{nameof(LobbyUpdateService)}] PlayerRegistry found at runtime, bridge created.");
            }

            void Detach(IPlayerRegistry playerRegistry)
            {
                _registryBridge?.Dispose();
                _registryBridge = null;
                Debug.Log($"[{nameof(LobbyUpdateService)}] PlayerRegistry removed at runtime, bridge disposed.");
            }
        }

        /// <summary>
        /// Fetches the initial lobby state, then subscribes to LobbyEvents and starts polling.
        /// Call once after joining. Throws if the initial state cannot be fetched;
        /// <paramref name="startCt"/> bounds only the startup.
        /// </summary>
        public async UniTask StartAsync(CancellationToken startCt = default)
        {
            ThrowIfDisposed();
            if (_cts != null)
                throw new InvalidOperationException($"[{nameof(LobbyUpdateService)}] Already started.");

            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            using (var startCts = CancellationTokenSource.CreateLinkedTokenSource(startCt, ct))
            {
                Lobby initialLobby = await LobbyService.Instance
                    .GetLobbyAsync(_lobbyId)
                    .AsUniTask()
                    .AttachExternalCancellation(startCts.Token);

                ct.ThrowIfCancellationRequested();
                _interpreter.ApplyChanges(initialLobby);
                _lastUpdateTime = Time.realtimeSinceStartup;
            }

            // Run in parallel: polling is the safety net for a failed/hung Wire subscription,
            // so it must not wait for the subscription result.
            SubscriptionLoopAsync(ct).Forget();
            PollLoopAsync(ct).Forget();
        }

        /// <summary>
        /// The only owner of the LobbyEvents subscription (fire-and-forget, so a hang never blocks polling):
        /// subscribe, wait until the subscription is lost, resubscribe. Failed attempts back off arithmetically
        /// and never stop until the service does. One loop means two attempts can never overlap.
        /// </summary>
        private async UniTaskVoid SubscriptionLoopAsync(CancellationToken ct)
        {
            try
            {
                await WaitForStableFramesAsync(ct);

                int failures = 0;
                bool lostRaised = false;
                while (true)
                {
                    var sub = new Subscription();
                    _current = sub;
                    try
                    {
                        await SubscribeToEventsAsync(sub, ct);
                        if (failures > 0)
                            Debug.Log($"[{nameof(LobbyUpdateService)}] Resubscribed after {failures} failed attempt(s).");
                        failures = 0;
                        lostRaised = false;

                        await sub.Lost.Task.AttachExternalCancellation(ct);
                        Debug.LogWarning($"[{nameof(LobbyUpdateService)}] LobbyEvents subscription lost (state {sub.LastState}), resubscribing.");
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        failures++;
                        Debug.LogWarning($"[{nameof(LobbyUpdateService)}] Resubscribe attempt {failures} failed (last Wire state {_lastWireState}): {DescribeSubscribeError(e)}");
                        if (failures >= SubscriptionLostAfterFailures && !lostRaised)
                        {
                            lostRaised = true;
                            Debug.LogWarning($"[{nameof(LobbyUpdateService)}] LobbyEvents down for {failures} attempts, polling only; still retrying.");
                            OnSubscriptionLost?.Invoke();
                        }
                    }

                    _current = null; // Before unsubscribing: our own Unsubscribed state must not look like a loss.
                    UnsubscribeFromEvents();

                    float delaySeconds = Mathf.Min(ResubscribeStepSeconds * Mathf.Max(failures, 1), ResubscribeMaxDelaySeconds);
                    await UniTask.Delay(TimeSpan.FromSeconds(delaySeconds), DelayType.Realtime, PlayerLoopTiming.Update, ct);
                }
            }
            catch (OperationCanceledException)
            {
                // Service stopped.
            }
            catch (Exception e)
            {
                Debug.LogException(e); // The loop is dead: polling is the only update path left.
            }
        }

        /// <summary>Waits for <see cref="SettleStableFrames"/> consecutive calm frames, but at most <see cref="SettleMaxWaitSeconds"/>.</summary>
        private static async UniTask WaitForStableFramesAsync(CancellationToken ct)
        {
            float deadline = Time.realtimeSinceStartup + SettleMaxWaitSeconds;
            int stable = 0;
            while (stable < SettleStableFrames && Time.realtimeSinceStartup < deadline)
            {
                await UniTask.Yield(PlayerLoopTiming.Update, ct);
                stable = Time.unscaledDeltaTime < SettleMaxFrameSeconds ? stable + 1 : 0;
            }
        }

        /// <summary>Includes the SDK inner exception: its text is the only place the server-side reason shows up.</summary>
        private static string DescribeSubscribeError(Exception e)
        {
            string text = $"{e.GetType().Name}: {e.Message}";
            if (e is LobbyServiceException lse)
                text += $" | reason {lse.Reason}";
            if (e.InnerException != null)
                text += $" | inner {e.InnerException.GetType().Name}: {e.InnerException.Message}";
            return text;
        }


        /// <summary>Stops the service and unsubscribes from all events. Safe to call repeatedly.</summary>
        public void Stop()
        {
            if (_stopped) return;
            _stopped = true;

            // Cancel before unsubscribing: Unsubscribed with a live token would trigger a resubscribe to the left lobby.
            CTSExtensions.SafeCancel(_cts);
            UnsubscribeFromEvents();
        }

        public void Dispose()
        {
            if (_disposed) return;
            Stop();
            _compositeDisposable?.Dispose();
            _registryBridge?.Dispose();
            _registryBridge = null;
            _disposed = true;
            // _cts is not disposed: background tasks finishing their cancellation may still read its token.
        }

        public void ForceUpdatePlayerRegistry()
        {
            if (_disposed || _registryBridge == null) return;

            var lobby = _interpreter.CurrentActualLobby;
            var localPlayer = lobby?.Players?.Find(p => p.Id == AuthenticationService.Instance.PlayerId);
            if (localPlayer == null)
            {
                Debug.LogWarning($"[{nameof(LobbyUpdateService)}] ForceUpdatePlayerRegistry skipped: local player is not in the lobby snapshot.");
                return;
            }

            _registryBridge.ForceUpdatePlayerRegistry(lobby, localPlayer);
            string nickname = localPlayer.Data != null && localPlayer.Data.TryGetValue(Keys.Nickname, out var nick) ? nick.Value : "?";
            Debug.Log($"[{nameof(LobbyUpdateService)}] The forced update of PlayerRegistry was completed successfully. Nickname: {nickname}");
        }

        /// <summary>
        /// Requests an immediate off-schedule lobby refresh; safe to call from UI.
        /// Returns false if the service is not running or the manual cooldown has not elapsed.
        /// </summary>
        public bool RequestLobbyRefresh()
        {
            if (_disposed || _cts == null || _cts.IsCancellationRequested)
            {
                Debug.LogWarning("[LobbyUpdateService] RequestLobbyRefresh ignored: service is not running.");
                return false;
            }

            float timeSinceLast = Time.realtimeSinceStartup - _lastManualRefreshTime;
            if (timeSinceLast < ManualCooldownSeconds)
            {
                Debug.Log($"[LobbyUpdateService] RequestLobbyRefresh ignored: cooldown ({timeSinceLast:F1}s / {ManualCooldownSeconds}s).");
                return false;
            }

            _lastManualRefreshTime = Time.realtimeSinceStartup;

            // FetchLobbyAsync already guards against parallel requests.
            RefreshLobbyAsync(_cts.Token).Forget();

            return true;
        }

        private async UniTask SubscribeToEventsAsync(Subscription sub, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var callbacks = new LobbyEventCallbacks();

            callbacks.LobbyChanged += _ =>
            {
                if (!ct.IsCancellationRequested)
                    RefreshLobbyAsync(ct).Forget();
            };

            // Notify the interpreter first, while CurrentActualLobby is still valid, then stop.
            callbacks.KickedFromLobby += () =>
            {
                if (ct.IsCancellationRequested) return; // Our own leave, not a kick.
                Debug.Log("[LobbyUpdateService] Kicked from lobby.");
                _interpreter.NotifyKicked();
                Stop();
            };

            callbacks.LobbyDeleted += () =>
            {
                if (ct.IsCancellationRequested) return;
                Debug.Log("[LobbyUpdateService] Lobby deleted.");
                _interpreter.NotifyLobbyDestroyed();
                Stop();
            };

            callbacks.LobbyEventConnectionStateChanged += state =>
            {
                Debug.Log($"[LobbyUpdateService] LobbyEvents connection state: {state}");

                // Stale attempts (already replaced or torn down by the loop) must not drive it.
                if (ct.IsCancellationRequested || !ReferenceEquals(_current, sub)) return;
                sub.LastState = state;
                _lastWireState = state;
                // Before Established, a failing subscribe throws by itself; the loop handles that.
                if (sub.Established && (state == LobbyEventConnectionState.Unsubscribed || state == LobbyEventConnectionState.Error))
                    sub.Lost.TrySetResult();
            };

            Task<ILobbyEvents> subscribeTask = LobbyService.Instance.SubscribeToLobbyEventsAsync(_lobbyId, callbacks);
            ILobbyEvents events;
            using (var timeoutCts = CTSExtensions.CreateTimeoutCts(SubscribeTimeout, ct))
            {
                try
                {
                    events = await subscribeTask.AsUniTask().AttachExternalCancellation(timeoutCts.Token);
                }
                catch (OperationCanceledException)
                {
                    // The subscription may land later; drop it or a live Wire channel stays on an abandoned lobby.
                    UnsubscribeWhenLandsAsync(subscribeTask).Forget();
                    if (ct.IsCancellationRequested) throw;
                    throw new TimeoutException($"[LobbyUpdateService] LobbyEvents subscription did not complete within {SubscribeTimeout.TotalSeconds}s.");
                }
            }

            if (ct.IsCancellationRequested)
            {
                UnsubscribeQuietly(events);
                ct.ThrowIfCancellationRequested();
            }

            _lobbyEvents = events;
            sub.Established = true;
            // The state may have flipped while the subscribe reply was in flight.
            if (sub.LastState == LobbyEventConnectionState.Unsubscribed || sub.LastState == LobbyEventConnectionState.Error)
                sub.Lost.TrySetResult();
            Debug.Log("[LobbyUpdateService] Subscribed to LobbyEvents.");
        }

        private static async UniTaskVoid UnsubscribeWhenLandsAsync(Task<ILobbyEvents> subscribeTask)
        {
            ILobbyEvents late;
            try { late = await subscribeTask; }
            catch { return; }
            UnsubscribeQuietly(late);
        }

        private static void UnsubscribeQuietly(ILobbyEvents events)
        {
            if (events == null) return;
            try
            {
                // Not awaited, but the error is observed so it doesn't surface as unobserved.
                events.UnsubscribeAsync().AsUniTask()
                    .Forget(e => Debug.Log($"[LobbyUpdateService] Unsubscribe skipped (connection already gone, expected on teardown): {e.Message}"));
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[LobbyUpdateService] Error during unsubscribe: {e.Message}");
            }
        }

        private void UnsubscribeFromEvents()
        {
            var events = _lobbyEvents;
            _lobbyEvents = null;
            UnsubscribeQuietly(events);
        }

        /// <summary>
        /// Fallback loop every <see cref="PollIntervalSeconds"/>, skipped if LobbyEvents updated recently.
        /// Realtime delay because DeltaTime delays stretch badly in a hidden browser tab.
        /// </summary>
        private async UniTaskVoid PollLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                bool cancelled = await UniTask.Delay(
                    TimeSpan.FromSeconds(PollIntervalSeconds),
                    DelayType.Realtime,
                    PlayerLoopTiming.Update,
                    ct
                ).SuppressCancellationThrow();

                if (cancelled || ct.IsCancellationRequested) break;

                float timeSinceLastUpdate = Time.realtimeSinceStartup - _lastUpdateTime;

                if (timeSinceLastUpdate < EventCooldownSeconds)
                    continue;

                await RefreshLobbyAsync(ct);
            }
        }

        private async UniTask RefreshLobbyAsync(CancellationToken ct)
        {
            var lobby = await FetchLobbyAsync(ct);
            // A result landing after Stop would overwrite the reset interpreter's CurrentActualLobby.
            if (lobby == null || ct.IsCancellationRequested) return;

            _interpreter.ApplyChanges(lobby);
            _lastUpdateTime = Time.realtimeSinceStartup;
            AfterSuccessfullUpdate?.Invoke(lobby);
        }

        /// <summary>
        /// GetLobbyAsync guarded against parallel calls. Returns null if busy, cancelled or failed.
        /// </summary>
        private async UniTask<Lobby> FetchLobbyAsync(CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return null;

            if (Interlocked.CompareExchange(ref _isFetching, 1, 0) != 0)
                return null;

            try
            {
                using var timeoutCts = CTSExtensions.CreateTimeoutCts(FetchTimeout, ct);
                return await LobbyService.Instance
                    .GetLobbyAsync(_lobbyId)
                    .AsUniTask()
                    .AttachExternalCancellation(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (LobbyServiceException e)
            {
                Debug.LogWarning($"[LobbyUpdateService] GetLobby failed: {e.Reason} — {e.Message}");
                OnFetchFailed?.Invoke(e);
                HandleFetchFailure(e, ct);
                return null;
            }
            catch (Exception e) when (e is NullReferenceException || e is Unity.Services.Core.ServicesInitializationException)
            {
                // The SDK throws NRE in WrappedLobbyService.TryCatchRequest when UnityServices are torn down
                // mid-request (e.g. stopping play mode); expected on shutdown. Release web builds
                // (Explicitly Thrown Only) can't catch runtime NREs at all.
                Debug.LogWarning($"[LobbyUpdateService] Fetch aborted: Unity Services were torn down mid-request. ({e.Message})");
                return null;
            }
            finally
            {
                Interlocked.Exchange(ref _isFetching, 0);
            }
        }

        /// <summary>
        /// Safety net for a missed LobbyDeleted/KickedFromLobby Wire event (Wire down, polling alive);
        /// otherwise the client would stay in a deleted lobby forever.
        /// </summary>
        private void HandleFetchFailure(LobbyServiceException e, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return;

            switch (e.Reason)
            {
                case LobbyExceptionReason.LobbyNotFound:
                case LobbyExceptionReason.EntityNotFound:
                    Debug.Log("[LobbyUpdateService] Lobby no longer exists (poll).");
                    _interpreter.NotifyLobbyDestroyed();
                    Stop();
                    break;

                case LobbyExceptionReason.Forbidden:
                    // No access means we are no longer in the lobby.
                    Debug.Log("[LobbyUpdateService] Lost access to the lobby (poll) — treating as kicked.");
                    _interpreter.NotifyKicked();
                    Stop();
                    break;
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(LobbyUpdateService));
        }
    }
}
