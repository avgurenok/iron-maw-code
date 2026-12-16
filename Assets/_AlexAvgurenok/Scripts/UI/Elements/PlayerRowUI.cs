using Avgurenok.API;
using System;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UI;
using Avgurenok.Gameplay;

namespace Avgurenok.UI
{
    /// <summary>One seat on the crew form: name, ready state, host mark, kick (host only), per-player voice volume.</summary>
    public class PlayerRowUI : MonoBehaviour
    {
        [SerializeField] private TMP_Text _nicknameText;
        [SerializeField] private TMP_Text _statusText;
        [SerializeField, FormerlySerializedAs("_ratingText")] private TMP_Text _recordText;
        [SerializeField] private GameObject _hostIcon;
        [SerializeField] private Button _kickButton;
        [SerializeField] private Slider _volumeSlider;
        [SerializeField] private TMP_Text _volumeSliderLabel;

        private string _playerId;

        private readonly Lazy<IVoiceMixerService> _lazyMixer = new(() => ServiceLocator.Resolve<IVoiceMixerService>());

        /// <summary>Null entry = empty seat.</summary>
        public void Setup(PlayerEntry entry, ILobbyRoomUIAdviser adviser)
        {
            if (entry == null)
            {
                if (_nicknameText) _nicknameText.text = Loc.T("— EMPTY SEAT —");
                if (_statusText) _statusText.text = "—";
                if (_recordText) _recordText.text = "—";
                if (_nicknameText) _nicknameText.color = PaperPalette.Ink;
                if (_hostIcon) _hostIcon.SetActive(false);
                if (_kickButton) _kickButton.gameObject.SetActive(false);
                if (_volumeSlider) _volumeSlider.gameObject.SetActive(false);
                if (_volumeSliderLabel) _volumeSliderLabel.gameObject.SetActive(false);
                return;
            }

            _playerId = entry.PlayerId;

            if (_nicknameText) _nicknameText.text = entry.IsLocal ? Loc.F("{0} (YOU)", entry.Nickname) : entry.Nickname;
            if (_statusText) _statusText.text = entry.IsReady ? Loc.T("READY") : Loc.T("NOT READY");
            if (_hostIcon) _hostIcon.SetActive(entry.IsHost);
            // The name is printed in the contributor's hair color (darkened if it is too pale for the paper).
            if (_nicknameText)
                _nicknameText.color = entry.HairColor >= 0 ? HairPalette.ForPaper(HairPalette.ColorOf((byte)entry.HairColor)) : PaperPalette.Ink;
            if (_recordText) _recordText.text = entry.BestMeters >= 0 ? StatsText.Km(entry.BestMeters) : "—";

            // Kick: only the local host sees it, never on their own row.
            if (_kickButton != null)
            {
                _kickButton.onClick.RemoveAllListeners();
                bool showKick = !entry.IsLocal && adviser?.Players != null && adviser.Players.Any(x => x.IsLocal && x.IsHost);
                _kickButton.gameObject.SetActive(showKick);
                if (showKick) _kickButton.onClick.AddListener(() => adviser.KickPlayerRequested(_playerId));
            }

            if (_volumeSlider)
            {
                bool showVolume = !entry.IsLocal;
                _volumeSlider.gameObject.SetActive(showVolume);
                _volumeSliderLabel.gameObject.SetActive(showVolume);
                if (showVolume)
                {
                    _volumeSlider.onValueChanged.RemoveAllListeners();
                    _volumeSlider.SetValueWithoutNotify(_lazyMixer.Value.GetRemoteVolume(entry.PlayerId));
                    _volumeSlider.onValueChanged.AddListener(v => _lazyMixer.Value.SetRemoteVolume(entry.PlayerId, v));
                }
            }
        }
    }
}
