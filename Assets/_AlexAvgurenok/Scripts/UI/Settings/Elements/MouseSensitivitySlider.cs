using Avgurenok.API;
using System;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    [RequireComponent(typeof(Slider))]
    public class MouseSensitivitySlider : MonoBehaviour, ISettingsUIElement
    {
        public bool IsInitialized { get; private set; } = false;
        private Slider _slider;
        private float MinSensitivity => InputQuery.MinMouseSensitivity;
        private float MaxSensitivity => InputQuery.MaxMouseSensitivity;

        // SERVICE LOCATOR
        private IInputReadService InputQuery => _lazyInputQuery.Value;
        private readonly Lazy<IInputReadService> _lazyInputQuery = new(() => ServiceLocator.Resolve<IInputReadService>());

        public void Initialize()
        {
            _slider = GetComponent<Slider>();
            IsInitialized = true;
        }
        public void SetValueFromSettings(SettingsData settings)
        {
            // Map sensitivity to 0..1 for the UI
            _slider.value = SensitivityToSlider(settings.MouseSensitivity);
        }

        public void WriteValueToSettings(ref SettingsData settings)
        {
            // Map the slider value back to sensitivity
            settings.MouseSensitivity = SliderToSensitivity(_slider.value);
        }




        private float SliderToSensitivity(float sliderValue)
        {
            // Geometric interpolation
            return MinSensitivity * Mathf.Pow(MaxSensitivity / MinSensitivity, sliderValue);
        }

        private float SensitivityToSlider(float sensitivity)
        {
            return Mathf.Log(sensitivity / MinSensitivity) / Mathf.Log(MaxSensitivity / MinSensitivity);
        }
    }
}