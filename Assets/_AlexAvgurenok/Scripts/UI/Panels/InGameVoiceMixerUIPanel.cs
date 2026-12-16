using Avgurenok.API;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>
    /// Voice block on the pause root sheet: own mic toggle plus one volume row per other player.
    /// Rebuilt on every enable, so the list is current whenever the pause menu opens.
    /// </summary>
    public class InGameVoiceMixerUIPanel : MonoBehaviour
    {
        [SerializeField, RequiredValue] private Toggle _micMuteToggle;
        [SerializeField, RequiredValue] private Transform _rowsContainer;
        [SerializeField, RequiredValue] private VoiceRowUI _rowPrefab;

        private readonly List<VoiceRowUI> _instancedRows = new();
        private IPlayerRegistry _playerRegistry;
        private IVoiceMixerService _mixer;

        private void Awake() => _micMuteToggle.onValueChanged.AddListener(HandleMuteToggled);

        private void OnEnable()
        {
            _mixer = ServiceLocator.Resolve<IVoiceMixerService>();
            _micMuteToggle.SetIsOnWithoutNotify(_mixer.IsLocalMicMuted());
            _mixer.OnLocalMicMuteChanged += OnMuteStateChanged;

            if (ServiceLocator.TryResolve(out _playerRegistry))
            {
                _playerRegistry.OnPlayerRegistered += HandlePlayersChanged;
                _playerRegistry.OnPlayerUnregistered += HandlePlayerLeft;
                RebuildRows();
            }
        }

        private void OnDisable()
        {
            if (_mixer != null) _mixer.OnLocalMicMuteChanged -= OnMuteStateChanged;
            if (_playerRegistry != null)
            {
                _playerRegistry.OnPlayerRegistered -= HandlePlayersChanged;
                _playerRegistry.OnPlayerUnregistered -= HandlePlayerLeft;
            }
            ClearRows();
        }

        private void OnDestroy() => _micMuteToggle.onValueChanged.RemoveListener(HandleMuteToggled);

        private void HandleMuteToggled(bool muted) => _mixer?.SetLocalMicMuted(muted);

        private void HandlePlayersChanged(PlayerInfo _) => RebuildRows();
        private void HandlePlayerLeft(string _) => RebuildRows();

        private void RebuildRows()
        {
            ClearRows();
            if (_playerRegistry == null || !_playerRegistry.IsActive) return;

            ulong localClientId = NetworkManager.Singleton.LocalClientId;

            _playerRegistry.ForEach(info =>
            {
                try
                {
                    if (info.ClientId == localClientId) return;

                    string lobbyId = info.LobbyPlayerId.ToString();
                    var row = Instantiate(_rowPrefab, _rowsContainer, false);
                    row.Setup(info.Nickname.ToString(), _mixer.GetRemoteVolume(lobbyId),
                        v => _mixer.SetRemoteVolume(lobbyId, v));
                    _instancedRows.Add(row);
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[{nameof(InGameVoiceMixerUIPanel)}] Failed to build row for {info.Nickname}: {ex}");
                }
            });
        }

        private void ClearRows()
        {
            foreach (var row in _instancedRows) if (row) Destroy(row.gameObject);
            _instancedRows.Clear();
        }

        private void OnMuteStateChanged(bool muted) => _micMuteToggle.SetIsOnWithoutNotify(muted);
    }
}
