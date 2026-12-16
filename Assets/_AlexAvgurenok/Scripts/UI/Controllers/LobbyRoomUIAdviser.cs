using Avgurenok.API;
using System;
using System.Collections.Generic;
using Unity.Services.Lobbies.Models;
using UnityEngine;

namespace Avgurenok.UI
{
    /// <summary>
    /// Lobby → crew form model: turns Lobby SDK events into a roster and crew info on the main thread, and
    /// turns form clicks into requests that LobbyFlowCoordinator carries out.
    /// </summary>
    public class LobbyRoomUIAdviser : MonoBehaviour, ILobbyRoomUIAdviser
    {
        // --- Events for UI to subscribe ---

        /// <summary>
        /// Confirmed player list + ready flags. Emitted on every lobby data change (join/leave/ready/etc).
        /// This is the single reconciliation point the UI uses to trust the server over its own optimism.
        /// </summary>
        public event Action<List<PlayerEntry>, int> OnPlayersChanged;

        public event Action<bool> OnCanStartChanged;
        public event Action<string, string, int, int> OnLobbyInfoChanged; // (name, code, current, max)
        public event Action<string, string, int, int> OnLobbyCreated;
        public event Action<bool> IJoinedLobby;

        // --- Requests handled by FlowCoordinator ---
        public event Action OnRequestStartGame;
        public event Action<bool> OnRequestChangeReady;
        public event Action OnRequestLeaveLobby;
        public event Action<string> OnRequestKickPlayer;

        // ---------- Read-only helpers for UI ----------
        public IReadOnlyList<PlayerEntry> Players => _players;
        public PlayerEntry LocalPlayerEntry => _players.Find(p => p.PlayerId == PlayerID);
        public bool IsPlayerReady => _lobbyReadService.IsPlayerReady(_currentLobby, PlayerID);
        public bool AreAllPlayersReady => _lobbyReadService.AreAllPlayersReady(_currentLobby);

        private readonly Lazy<ILobbyReadService> _lazyLobbyReadService =
            new(() => ServiceLocator.Resolve<ILobbyReadService>());
        private ILobbyReadService _lobbyReadService => _lazyLobbyReadService.Value;

        private readonly Lazy<ILobbyEventsService> _lazyLobbyEventsService =
            new(() => ServiceLocator.Resolve<ILobbyEventsService>());
        private ILobbyEventsService _lobbyEventsService => _lazyLobbyEventsService.Value;

        private string PlayerID => _lobbyReadService.AuthenticatorPlayerId;

        [SerializeField, RequiredValue] private LobbySettingsSO _privateLobbySettings;
        [SerializeField, RequiredValue] private LobbySettingsSO _publicLobbySettings;

        private LobbySettingsSO _cachedLobbySettings;
        private readonly List<PlayerEntry> _players = new();
        private Lobby _currentLobby;

        // Main-thread queue: Lobby SDK callbacks can arrive off the main thread.
        private readonly Queue<Action> _mainThreadActions = new();
        private readonly object _mainThreadLock = new();

        private readonly CompositeDisposable _disposables = new();

        private void Awake()
        {
            if (_lobbyReadService == null)
            {
                Debug.LogWarning("LobbyRoomUIAdviser: LobbyReadService reference is null.");
                return;
            }
            if (_lobbyEventsService == null)
            {
                Debug.LogWarning("LobbyRoomUIAdviser: LobbyEventsService reference is null.");
                return;
            }

            Subs.Subscribe(
                () => _lobbyReadService.OnLobbyCreated += HandleLobbyChanged,
                () => _lobbyReadService.OnLobbyCreated -= HandleLobbyChanged,
                _disposables);

            Subs.Subscribe(
                () => _lobbyReadService.OnLobbyCreated += HandleLobbyCreated,
                () => _lobbyReadService.OnLobbyCreated -= HandleLobbyCreated,
                _disposables);

            Subs.Subscribe(
                () => _lobbyEventsService.OnPlayerJoined += HandlePlayerJoined,
                () => _lobbyEventsService.OnPlayerJoined -= HandlePlayerJoined,
                _disposables);

            Subs.Subscribe(
                () => _lobbyEventsService.OnLobbyDataChanged += HandleLobbyDataChanged,
                () => _lobbyEventsService.OnLobbyDataChanged -= HandleLobbyDataChanged,
                _disposables);

            Subs.Subscribe(
                () => _lobbyEventsService.OnPlayerDataChanged += HandlePlayerDataChanged,
                () => _lobbyEventsService.OnPlayerDataChanged -= HandlePlayerDataChanged,
                _disposables);

            Subs.Subscribe(
                () => _lobbyEventsService.OnPlayerLeft += HandlePlayerLeft,
                () => _lobbyEventsService.OnPlayerLeft -= HandlePlayerLeft,
                _disposables);
        }

        /// <summary>Can be called multiple times to force a manual resync.</summary>
        public void SetupManually(Lobby lobby) => HandleLobbyChanged(lobby);

        private void OnDestroy() => _disposables.Dispose();

        private void Update()
        {
            lock (_mainThreadLock)
            {
                while (_mainThreadActions.Count > 0)
                {
                    try { _mainThreadActions.Dequeue()?.Invoke(); }
                    catch (Exception ex) { Debug.LogError($"LobbyRoomUIAdviser: Exception in main-thread action: {ex}"); }
                }
            }
        }

        // ========== Public API for UI ==========

        /// <summary>
        /// Emits a request only — the FlowCoordinator performs the actual Lobby Service call
        /// and confirms/denies asynchronously via the normal lobby-changed events.
        /// </summary>
        public void SetReadyRequested(bool isReady) => OnRequestChangeReady?.Invoke(isReady);

        public void StartGameRequested() => OnRequestStartGame?.Invoke();

        public void LeaveLobbyRequested() => OnRequestLeaveLobby?.Invoke();

        public void KickPlayerRequested(string playerId) => OnRequestKickPlayer?.Invoke(playerId);

        // ========== Internal handlers ==========

        private void HandleLobbyChanged(Lobby lobby)
        {
            EnqueueOnMainThread(() =>
            {
                _currentLobby = lobby;
                if (lobby == null)
                {
                    Debug.LogWarning("LobbyRoomUIAdviser: Lobby reference is null.");
                    return;
                }

                _cachedLobbySettings = lobby.IsPrivate ? _privateLobbySettings : _publicLobbySettings;
                BuildPlayersFromLobby(lobby);

                int current = lobby.Players?.Count ?? 0;
                int max = ResolveMaxPlayers(lobby, current);
                OnLobbyInfoChanged?.Invoke(lobby.Name, lobby.LobbyCode ?? string.Empty, current, max);
            });
        }

        private void HandleLobbyCreated(Lobby lobby)
        {
            EnqueueOnMainThread(() =>
            {
                _cachedLobbySettings = lobby.IsPrivate ? _privateLobbySettings : _publicLobbySettings;
                int current = lobby.Players?.Count ?? 0;
                int max = ResolveMaxPlayers(lobby, current);
                OnLobbyCreated?.Invoke(lobby.Name, lobby.LobbyCode ?? string.Empty, current, max);
            });
        }

        private void HandlePlayerLeft(Lobby newStateLobby, string playerID)
        {
            if (playerID == null) return;

            if (playerID == _lobbyReadService.AuthenticatorPlayerId)
            {
                EnqueueOnMainThread(() =>
                {
                    _currentLobby = null;
                    _players.Clear();
                    OnPlayersChanged?.Invoke(new List<PlayerEntry>(_players), 0);
                    OnLobbyInfoChanged?.Invoke(string.Empty, string.Empty, 0, _cachedLobbySettings != null ? _cachedLobbySettings.MaxPlayers : 0);
                    OnCanStartChanged?.Invoke(false);
                    _cachedLobbySettings = null;
                });
            }
            else
            {
                HandleLobbyChanged(newStateLobby);
            }
        }

        private void HandlePlayerJoined(Lobby newStateLobby, Player player)
        {
            HandleLobbyChanged(newStateLobby);
            if (player.Id != _lobbyReadService.AuthenticatorPlayerId) return;

            bool readyState = _lobbyReadService.IsPlayerReady(newStateLobby, player.Id);
            IJoinedLobby?.Invoke(readyState);
        }

        private void HandleLobbyDataChanged(Lobby newStateLobby, string key, DataObject data) =>
            HandleLobbyChanged(newStateLobby);

        private void HandlePlayerDataChanged(Lobby newStateLobby, Player player) =>
            HandleLobbyChanged(newStateLobby);

        // ========== Utility / mapping ==========

        private void BuildPlayersFromLobby(Lobby lobby)
        {
            _players.Clear();

            if (lobby.Players != null)
            {
                foreach (var p in lobby.Players)
                    _players.Add(BuildPlayerEntry(p, lobby));
            }

            int maxPlayers = ResolveMaxPlayers(lobby, _players.Count);
            int emptySlots = maxPlayers - _players.Count;

            // This is the reconciliation tick the UI trusts over any local optimistic guess.
            OnPlayersChanged?.Invoke(new List<PlayerEntry>(_players), emptySlots);
        }

        private PlayerEntry BuildPlayerEntry(Player p, Lobby lobby)
        {
            string nickname = p.Data != null && p.Data.TryGetValue(Keys.Nickname, out var pd) ? pd.Value : (p.Id ?? "Player");
            bool isReady = p.Data != null && p.Data.TryGetValue(Keys.IsReady, out var rd) && bool.TryParse(rd.Value, out var ok) && ok;

            int best = p.Data != null && p.Data.TryGetValue(Keys.BestMeters, out var rt)
                && int.TryParse(rt.Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int parsed)
                ? Math.Max(0, parsed) : -1;

            int hair = p.Data != null && p.Data.TryGetValue(Keys.HairColor, out var hd)
                && int.TryParse(hd.Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int parsedHair)
                && parsedHair >= 0 && parsedHair < HairPalette.Count
                ? parsedHair : -1;

            return new PlayerEntry(p.Id, nickname, p.Id == lobby.HostId, p.Id == PlayerID, isReady, best, hair);
        }

        private int ResolveMaxPlayers(Lobby lobby, int currentCount) =>
            _cachedLobbySettings != null ? _cachedLobbySettings.MaxPlayers : (lobby.MaxPlayers == 0 ? currentCount : lobby.MaxPlayers);

        private void EnqueueOnMainThread(Action a)
        {
            lock (_mainThreadLock)
            {
                _mainThreadActions.Enqueue(a);
            }
        }
    }
}