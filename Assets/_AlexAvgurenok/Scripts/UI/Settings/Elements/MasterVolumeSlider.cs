using Avgurenok.API;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    [RequireComponent(typeof(Slider))]
    public class MasterVolumeSlider : MonoBehaviour, ISettingsUIElement
    {
        public Slider Slider { get; private set; }
        public bool IsInitialized { get; private set; } = false;
        public void Initialize()
        {
            Slider = GetComponent<Slider>();
            IsInitialized = true;
        }

        public void SetValueFromSettings(SettingsData settings)
        {
            Slider.value = settings.MasterVolume;
        }

        public void WriteValueToSettings(ref SettingsData settings)
        {
            settings.MasterVolume = Slider.value;
        }
    }
}