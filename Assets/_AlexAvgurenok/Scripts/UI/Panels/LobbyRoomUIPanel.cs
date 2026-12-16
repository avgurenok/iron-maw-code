using Avgurenok.API;
using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Avgurenok.Gameplay;

namespace Avgurenok.UI
{
    /// <summary>
    /// The crew form: roster, crew info, ready/start/leave and own mic. Ready uses an optimistic toggle:
    /// the line reacts on click, then reconciles against the confirmed lobby state.
    /// </summary>
    public class LobbyRoomUIPanel : UIPanel
    {
        [Header("Controller")]
        [SerializeField, RequiredValue] private InterfaceReference<ILobbyRoomUIAdviser, MonoBehaviour> _lazyController;

        [Header("Info")]
        [SerializeField, RequiredValue] private TMP_Text _lobbyNameText;
        [SerializeField, RequiredValue] private TMP_Text _lobbyCodeText;
        [SerializeField, RequiredValue] private TMP_Text _playersCountText;

        [Header("Player list")]
        [SerializeField, RequiredValue] private Transform _playerListContainer;
        [SerializeField, RequiredValue] private PlayerRowUI _playerRowPrefab;

        [Header("Buttons")]
        [SerializeField, RequiredValue] private Button _readyButton;
        [SerializeField, RequiredValue] private Button _startButton;
        [SerializeField, RequiredValue] private Button _leaveButton;
        [SerializeField, RequiredValue] private TMP_Text _readyButtonText;
        // Same pixel check as the paper checkboxes, laid over the "[ ]" of the ready line.
        [SerializeField, RequiredValue] private Graphic _readyMark;
        [TextArea(2, 3)]
        [SerializeField, RequiredValue] private string _readyTextOnButton;
        [TextArea(2, 3)]
        [SerializeField, RequiredValue] private string _unreadyTextOnButton;
        [TextArea(2, 3)]
        [SerializeField, RequiredValue] private string _pendingTextOnButton;


        [Header("Own mic")]
        [SerializeField, RequiredValue] private Toggle _micMuteToggle;


        [Header("Ready toggle tuning")]
        [Tooltip("If no confirmed state arrives within this window, the optimistic guess is rolled back.")]
        [SerializeField] private float _confirmationTimeoutSeconds = 4f;

        private readonly List<PlayerRowUI> _instancedRows = new();
        private readonly CompositeDisposable _disposables = new();
        private ILobbyRoomUIAdviser _adviser => _lazyController.Value;

        private readonly Lazy<IVoiceMixerService> _lazyMixer = new(() => ServiceLocator.Resolve<IVoiceMixerService>());

        // Optimistic UI state: what we asked for, distinct from what the server confirmed.
        private bool? _pendingReady;
        private CancellationTokenSource _pendingTimeoutCts;

        private bool _micBound;
        // Last confirmed state; the lobby may not exist yet when the panel first opens, so never ask the adviser here.
        private bool _lastReady;

        public override void HandleOpen()
        {
            base.HandleOpen();
            // First launch: lobby events can fire before this panel subscribed, so paint the line on open.
            if (IsInitialized && !_pendingReady.HasValue) UpdateReadyButtonText(_lastReady);
        }

        private void OnMuteStateChanged(bool muted) => _micMuteToggle.SetIsOnWithoutNotify(muted);

        /// <summary>Only the host sees START THE RUN.</summary>
        public void SetHostControls(bool isHost) => _startButton.gameObject.SetActive(isHost);

        protected override void OnInitialize()
        {
            if (_adviser == null)
            {
                Debug.LogWarning("LobbyRoomUI: _adviser reference not set. You must assign a ILobbyRoomUIAdviser.");
                enabled = false;
                return;
            }

            UpdateReadyButtonText(_lastReady);
            _readyButton.onClick.AddListener(OnReadyClicked);
            _startButton.onClick.AddListener(() => _adviser.StartGameRequested());
            _leaveButton.onClick.AddListener(() => _adviser.LeaveLobbyRequested());

            Subs.Subscribe(
                () => _adviser.OnPlayersChanged += HandlePlayersChanged,
                () => _adviser.OnPlayersChanged -= HandlePlayersChanged,
                _disposables);

            Subs.Subscribe(
                () => _adviser.OnLobbyCreated += HandleLobbyCreated,
                () => _adviser.OnLobbyCreated -= HandleLobbyCreated,
                _disposables);

            Subs.Subscribe(
                () => _adviser.IJoinedLobby += HandleIJoinedLobby,
                () => _adviser.IJoinedLobby -= HandleIJoinedLobby,
                _disposables);

            void OnCanStartChangedHandler(bool canStart)
            {
                if (_startButton) _startButton.interactable = canStart;
            }
            Subs.Subscribe(
                () => _adviser.OnCanStartChanged += OnCanStartChangedHandler,
                () => _adviser.OnCanStartChanged -= OnCanStartChangedHandler,
                _disposables);

            Subs.Subscribe(
                () => _adviser.OnLobbyInfoChanged += UpdateLobbyInfo,
                () => _adviser.OnLobbyInfoChanged -= UpdateLobbyInfo,
                _disposables);

            _micMuteToggle.SetIsOnWithoutNotify(_lazyMixer.Value.IsLocalMicMuted());
            _micMuteToggle.onValueChanged.AddListener(muted => _lazyMixer.Value.SetLocalMicMuted(muted));
            _lazyMixer.Value.OnLocalMicMuteChanged += OnMuteStateChanged;
            _micBound = true;
        }

        private void OnDestroy()
        {
            _pendingTimeoutCts?.Cancel();
            _pendingTimeoutCts?.Dispose();
            _disposables.Dispose();
            if (_micBound && ServiceLocator.TryResolve(out IVoiceMixerService mixer)) mixer.OnLocalMicMuteChanged -= OnMuteStateChanged;
        }

        // ========== Ready button: optimistic toggle ==========

        private void OnReadyClicked()
        {
            // Debounce: while a request is in flight, ignore further clicks instead of stacking requests.
            if (_pendingReady.HasValue) return;

            bool requestedReady = !_adviser.IsPlayerReady;
            _pendingReady = requestedReady;
            RenderReadyButton();

            _adviser.SetReadyRequested(requestedReady);
            ArmConfirmationTimeout();
        }

        /// <summary>
        /// Confirmed state arrived from the server. Reconcile: if it matches our guess, clear pending.
        /// If it contradicts our guess, the server wins — pending is dropped either way.
        /// </summary>
        private void ReconcileReadyState(bool confirmedReady)
        {
            CancelConfirmationTimeout();
            _pendingReady = null;
            UpdateReadyButtonText(confirmedReady);
        }

        private void ArmConfirmationTimeout()
        {
            CancelConfirmationTimeout();
            _pendingTimeoutCts = new CancellationTokenSource();
            WaitForConfirmationAsync(_pendingTimeoutCts.Token).Forget();
        }

        private void CancelConfirmationTimeout()
        {
            _pendingTimeoutCts?.Cancel();
            _pendingTimeoutCts?.Dispose();
            _pendingTimeoutCts = null;
        }

        private async UniTaskVoid WaitForConfirmationAsync(CancellationToken token)
        {
            bool cancelled = await UniTask.Delay(TimeSpan.FromSeconds(_confirmationTimeoutSeconds), cancellationToken: token)
                .SuppressCancellationThrow();
            if (cancelled || token.IsCancellationRequested) return;

            // Server never confirmed in time — roll back to last known truth instead of lying to the player.
            Debug.LogWarning("LobbyRoomUI: Ready confirmation timed out, rolling back optimistic state.");
            _pendingReady = null;
            RenderReadyButton();
        }

        private void RenderReadyButton()
        {
            if (!_readyButtonText) return;
            if (_pendingReady.HasValue)
            {
                _readyButtonText.text = Loc.T(_pendingTextOnButton);
                _readyButtonText.color = PaperPalette.Ink;
                if (_readyMark) _readyMark.enabled = false;
                return;
            }
            UpdateReadyButtonText(_adviser.IsPlayerReady);
        }

        // Not ready = stamp red, the one line on the sheet that must be noticed; ready settles back to plain ink.
        private void UpdateReadyButtonText(bool ready)
        {
            _lastReady = ready;
            if (!_readyButtonText) return;
            _readyButtonText.text = Loc.T(ready ? _readyTextOnButton : _unreadyTextOnButton);
            _readyButtonText.color = ready ? PaperPalette.Ink : PaperPalette.Stamp;
            if (_readyMark)
            {
                _readyMark.enabled = ready;
                _readyMark.color = _readyButtonText.color;
            }
        }

        // ========== Adviser event handlers ==========

        private void UpdateLobbyInfo(string name, string code, int current, int max)
        {
            if (_lobbyNameText) _lobbyNameText.text = name;
            if (_lobbyCodeText) _lobbyCodeText.text = string.IsNullOrEmpty(code) ? string.Empty : code;
            if (_playersCountText) _playersCountText.text = $"{current} / {max}";
        }

        private void HandleLobbyCreated(string name, string code, int current, int max) =>
            ReconcileReadyState(_adviser.IsPlayerReady);

        private void HandleIJoinedLobby(bool readiness) => ReconcileReadyState(readiness);

        private void HandlePlayersChanged(List<PlayerEntry> players, int emptySlots)
        {
            for (int i = _playerListContainer.childCount - 1; i >= 0; i--)
                Destroy(_playerListContainer.GetChild(i).gameObject);

            _instancedRows.Clear();

            foreach (var p in players)
            {
                var playerRow = Instantiate(_playerRowPrefab, _playerListContainer, false);
                ResetLocalZ(playerRow.transform);
                playerRow.Setup(p, _adviser);
                _instancedRows.Add(playerRow);
            }

            for (int i = 0; i < emptySlots; i++)
            {
                var placeholderRow = Instantiate(_playerRowPrefab, _playerListContainer, false);
                ResetLocalZ(placeholderRow.transform);
                placeholderRow.Setup(null, _adviser);
                _instancedRows.Add(placeholderRow);
            }

            // This is the "any lobby update" tick — always reconcile our own ready state against it.
            ReconcileReadyState(_adviser.IsPlayerReady);
        }

        private static void ResetLocalZ(Transform t) =>
            t.localPosition = new Vector3(t.localPosition.x, t.localPosition.y, 0f);
    }
}