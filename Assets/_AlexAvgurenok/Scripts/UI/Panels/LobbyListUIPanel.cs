using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using Unity.Services.Lobbies.Models;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>
    /// The "find a crew" sheet: lists open crews from ILobbyReadService, fullest first then best link,
    /// and asks to join one. Link ratings fill in once the Relay latencies are measured.
    /// </summary>
    public class LobbyListUIPanel : UIPanel
    {
        public event Action OnRequestRefreshLobbyList;
        public event Action OnRequestJoinByCode;
        public event Action<string> OnRequestJoinByPassword;
        public event Action<string> OnRequestJoinById;

        [SerializeField, RequiredValue] private Transform _container;
        [SerializeField, RequiredValue] private LobbyListItemUI _itemPrefab;
        [SerializeField, RequiredValue] private Button _joinByCodeButton;
        [SerializeField, RequiredValue] private Button _refreshButton;
        [SerializeField, RequiredValue] private Button _cancelButton;
        [SerializeField, RequiredValue] private TextMeshProUGUI _lobbyCounterText;
        [Tooltip("Shown while the list is empty, so an empty sheet reads as 'nobody is out there', not as 'still loading'.")]
        [SerializeField] private GameObject _emptyHint;

        private readonly Lazy<ILobbyReadService> _lobbyRead = new(() => ServiceLocator.Resolve<ILobbyReadService>());
        private readonly Lazy<IConnectionQualityService> _quality = new(() => ServiceLocator.Resolve<IConnectionQualityService>());
        private readonly CompositeDisposable _disposables = new();
        private List<Lobby> _shown = new();

        // An empty catch here once fired 465 times in a macOS run without saying what failed. Log it once.
        private bool _clearFailureLogged;

        protected override void OnInitialize()
        {
            void Refresh() => OnRequestRefreshLobbyList?.Invoke();
            void JoinByCode() => OnRequestJoinByCode?.Invoke();

            _disposables.AddSubscriptions(
                (() => _refreshButton.onClick.AddListener(Refresh), () => _refreshButton.onClick.RemoveListener(Refresh)),
                (() => _joinByCodeButton.onClick.AddListener(JoinByCode), () => _joinByCodeButton.onClick.RemoveListener(JoinByCode)),
                (() => _cancelButton.onClick.AddListener(RequestClose), () => _cancelButton.onClick.RemoveListener(RequestClose)),
                (() => _lobbyRead.Value.OnLobbyListRefreshed += HandleLobbyListRefreshed,
                 () => _lobbyRead.Value.OnLobbyListRefreshed -= HandleLobbyListRefreshed));
        }

        private void OnDestroy() => _disposables.Dispose();

        public override void HandleOpen()
        {
            bool wasOpen = IsShown;
            base.HandleOpen();
            if (!wasOpen) MeasureLinksThenRedrawAsync().Forget();
        }

        // QoS takes a few seconds on the first open; the rows show "?" until then.
        private async UniTaskVoid MeasureLinksThenRedrawAsync()
        {
            try
            {
                await _quality.Value.WarmUpAsync(destroyCancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (this != null && gameObject.activeInHierarchy) HandleLobbyListRefreshed(_shown);
        }

        private void HandleLobbyListRefreshed(List<Lobby> lobbies)
        {
            Clear();
            IConnectionQualityService quality = _quality.Value;
            _shown = (lobbies ?? new List<Lobby>())
                .OrderByDescending(LobbyFacts.PlayerCount)
                .ThenBy(quality.EstimateRttMs)
                .ToList();
            lobbies = _shown;

            int count = lobbies?.Count ?? 0;
            if (_emptyHint != null) _emptyHint.SetActive(count == 0);
            _lobbyCounterText.text = count.ToString();
            if (count == 0) return;

            foreach (var lobby in lobbies)
            {
                var item = Instantiate(_itemPrefab, _container, false);
                Vector3 p = item.transform.localPosition;
                item.transform.localPosition = new Vector3(p.x, p.y, 0f);
                item.Setup(lobby, quality.Rate(lobby), RequestJoin);
            }
        }

        private void Clear()
        {
            if (_container == null) return; // destroyed or never built: nothing to clear

            try
            {
                for (int i = _container.childCount - 1; i >= 0; i--)
                    Destroy(_container.GetChild(i).gameObject);
            }
            catch (Exception e)
            {
                if (_clearFailureLogged) return;
                _clearFailureLogged = true;
                Debug.LogWarning($"LobbyListUIPanel: Failed to clear lobby list items — {e.GetType().Name}: {e.Message}", this);
            }
        }

        private void RequestJoin(Lobby lobby)
        {
            if (LobbyFacts.HasPassword(lobby)) OnRequestJoinByPassword?.Invoke(lobby.Id);
            else OnRequestJoinById?.Invoke(lobby.Id);
        }
    }
}
