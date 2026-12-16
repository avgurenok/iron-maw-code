using Avgurenok.API;
using System;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>
    /// Drop-in slider for the session-scoped VoiceChat mixer volume. Reused as-is inside both
    /// LobbyRoomUIPanel and InGameVoiceMixerUIPanel — always re-reads the live value on enable
    /// so it never shows a stale/inspector-authored number.
    /// </summary>
    public class VoiceChatVolumeSliderUI : MonoBehaviour
    {
        [SerializeField, RequiredValue] private Slider _volumeSlider;

        private readonly Lazy<IVoiceChatVolumeService> _lazyVolume = new(() => ServiceLocator.Resolve<IVoiceChatVolumeService>());

        private void OnEnable()
        {
            _volumeSlider.onValueChanged.RemoveListener(OnSliderChanged);
            _volumeSlider.SetValueWithoutNotify(_lazyVolume.Value.GetVoiceChatVolumeNormalized());
            _volumeSlider.onValueChanged.AddListener(OnSliderChanged);

            _lazyVolume.Value.OnVoiceChatVolumeChanged += HandleExternalChange;
        }

        private void OnDisable()
        {
            _volumeSlider.onValueChanged.RemoveListener(OnSliderChanged);
            _lazyVolume.Value.OnVoiceChatVolumeChanged -= HandleExternalChange;
        }

        private void OnSliderChanged(float value01) => _lazyVolume.Value.SetVoiceChatVolumeNormalized(value01);

        // Keeps both instances (lobby + in-game) in sync if either one is somehow live at once, and reflects ResetForNewSession().
        private void HandleExternalChange(float value01) => _volumeSlider.SetValueWithoutNotify(value01);
    }
}