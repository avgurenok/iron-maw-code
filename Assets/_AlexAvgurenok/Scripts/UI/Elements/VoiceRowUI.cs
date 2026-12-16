using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>Minimal in-game voice mixer row: nickname + slider, no ready/kick.</summary>
    public class VoiceRowUI : MonoBehaviour
    {
        [SerializeField, RequiredValue] private TMP_Text _nicknameText;
        [SerializeField, RequiredValue] private Slider _volumeSlider;

        public void Setup(string nickname, float initialVolume, System.Action<float> onChanged)
        {
            _nicknameText.text = nickname;
            _volumeSlider.onValueChanged.RemoveAllListeners();
            _volumeSlider.SetValueWithoutNotify(initialVolume);
            _volumeSlider.onValueChanged.AddListener(v => onChanged(v));
        }
    }
}