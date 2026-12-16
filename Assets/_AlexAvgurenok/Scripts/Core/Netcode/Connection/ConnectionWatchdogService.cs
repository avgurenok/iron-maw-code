using Avgurenok.API;
using System;
using Unity.Netcode;
using Unity.Services.Lobbies.Models;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Avgurenok.Core
{
    // Listens for forced session termination (host closed lobby, we got kicked, or the
    // NGO transport dropped) for the whole app lifetime, not just while lobby UI is alive.
    public sealed class ConnectionWatchdogService : IConnectionWatchdogService, IInitializable
    {
        public event Action<SessionEndReason> OnForcedSessionEnd;
        public bool IsInitialized { get; private set; }

        // Sticky last reason: the host can vanish while the Game scene is still loading and nobody
        // is subscribed yet, so late subscribers (PauseMenuFlowCoordinator.Attach) check it on attach.
        // It must be consumed, or the next healthy session would get a phantom forced end.
        public SessionEndReason? PendingSessionEndReason { get; private set; }

        private readonly Lazy<ILobbyEventInterpreter> _lobbyEventInterpreter = new(() =>
            ServiceLocator.Resolve<ILobbyEventInterpreter>());
        private readonly Lazy<INetworkSceneTransitioner> _networkSceneTransitioner = new(() =>
            ServiceLocator.Resolve<INetworkSceneTransitioner>());

        public void Initialize()
        {
            if (IsInitialized) return;
            IsInitialized = true;

            _lobbyEventInterpreter.Value.OnLobbyDestroyed += HandleLobbyDestroyed;
            _lobbyEventInterpreter.Value.OnIWasKicked += HandleIWasKicked;

            // When the host leaves, clients often get only the NGO disconnect and no Lobby event at all;
            // the transport-level signal is earlier and more reliable for host loss.
            _networkSceneTransitioner.Value.OnLocalClientUnexpectedDisconnect += HandleLocalClientDisconnect;
        }

        private SessionEndReason? _lobbyLostDuringRun;
        private SessionEndReason? _menuNotice;
        private bool _menuNoticeWasHost;
        private bool _raisedAsHost; // captured at Raise: by the time a subscriber reacts, Shutdown may have cleared IsServer

        private void HandleLobbyDestroyed(Lobby _) => RaiseLobbySignal(SessionEndReason.LobbyClosed);
        private void HandleIWasKicked(Lobby _) => RaiseLobbySignal(SessionEndReason.Kicked);

        // During a run Netcode IS the session; the Lobby is only the crew listing. The Lobby service drops a member
        // whose Relay link it believes dead (~2 min after a long freeze or a background tab, even a solo host:
        // build 4 playtest, 2026-12-09), while a host's deliberate kick disconnects Netcode first (ClientKickingService).
        // So with the run's Netcode up, a lobby loss must not end the run; the next MainMenu deals with the listing.
        private void RaiseLobbySignal(SessionEndReason reason)
        {
            if (IsRunSessionAlive())
            {
                _lobbyLostDuringRun = reason;
                Debug.LogWarning($"[{nameof(ConnectionWatchdogService)}] Lobby signal '{reason}' during the run while Netcode " +
                                 "is connected: the run goes on, the crew listing is gone.");
                return;
            }
            Raise(reason);
        }

        private static bool IsRunSessionAlive()
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsListening || nm.ShutdownInProgress) return false;
            if (!nm.IsServer && !nm.IsConnectedClient) return false;
            return SceneManager.GetSceneByName(ScenesKeys.Game).IsValid();
        }

        // Fires for ANY disconnect, including our own voluntary leave; the subscriber must filter that out
        // (see PauseMenuFlowCoordinator._isLeavingSession). A host's kick arrives here first, with its reason.
        private void HandleLocalClientDisconnect(string reason) =>
            Raise(reason == KickReasons.ByHost ? SessionEndReason.Kicked : SessionEndReason.HostLost);

        private void Raise(SessionEndReason reason)
        {
            Debug.Log($"[{nameof(ConnectionWatchdogService)}] Forced session end: {reason}");

            NetworkManager nm = NetworkManager.Singleton;
            _raisedAsHost = nm != null && nm.IsServer;

            // Set before Invoke so synchronous subscribers already see it.
            PendingSessionEndReason = reason;
            OnForcedSessionEnd?.Invoke(reason);
        }

        public void RememberMenuNotice(SessionEndReason reason)
        {
            _menuNotice = reason;
            _menuNoticeWasHost = _raisedAsHost;
        }

        public bool TryTakeMenuNotice(out SessionEndReason reason, out bool wasHost)
        {
            reason = _menuNotice.GetValueOrDefault();
            wasHost = _menuNoticeWasHost;
            bool has = _menuNotice.HasValue;
            _menuNotice = null;
            return has;
        }

        public bool TryTakeLobbyLostDuringRun(out SessionEndReason reason)
        {
            reason = _lobbyLostDuringRun.GetValueOrDefault();
            bool has = _lobbyLostDuringRun.HasValue;
            _lobbyLostDuringRun = null;
            return has;
        }

        /// <summary>
        /// Consumes the sticky forced-end reason, if any. Call right after subscribing to
        /// OnForcedSessionEnd so an event that fired earlier is not missed. Idempotent.
        /// </summary>
        public bool TryConsumePendingSessionEnd(out SessionEndReason reason)
        {
            if (PendingSessionEndReason.HasValue)
            {
                reason = PendingSessionEndReason.Value;
                PendingSessionEndReason = null;
                return true;
            }

            reason = default;
            return false;
        }
    }
}