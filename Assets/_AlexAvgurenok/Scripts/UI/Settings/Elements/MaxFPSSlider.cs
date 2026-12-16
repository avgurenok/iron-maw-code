using Avgurenok.API;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    // Discrete slider: a continuous 30..240 range makes it hard to hit 60 or 144
    // with the mouse, and those are exactly what players pick.
    [RequireComponent(typeof(Slider))]
    public class MaxFPSSlider : SettingsUIElementBase, ISettingsUIDependent
    {
        private static readonly int[] AllPresets =
            { 30, 45, 60, 75, 90, 120, 144, 165, 180, 240, 300, 360 };

        // Used only when ISettingsReadService is unavailable, e.g. when the
        // settings scene is opened without the bootstrap.
        private const int FallbackMinFPS = 30;
        private const int FallbackMaxFPS = 360;

        public Slider Slider { get; private set; }

        private readonly List<int> _presets = new();
        private int _unlimitedIndex;

        protected override void OnInitialize()
        {
            Slider = GetComponent<Slider>();
            BuildPresets();

            Slider.wholeNumbers = true;
            Slider.minValue = 0;
            Slider.maxValue = _unlimitedIndex;
            Slider.onValueChanged.AddListener(_ => RaiseUserChanged());
        }

        // TryResolve, not Lazy: Lazy would cache the exception forever
        // if the service comes up after settings are first opened.
        private void BuildPresets()
        {
            int min = FallbackMinFPS;
            int max = FallbackMaxFPS;

            if (ServiceLocator.TryResolve(out ISettingsReadService settings))
            {
                min = settings.MinFPS;
                max = settings.MaxFPS;
            }

            _presets.Clear();
            foreach (int preset in AllPresets)
            {
                if (preset >= min && preset <= max) _presets.Add(preset);
            }

            if (_presets.Count == 0) _presets.Add(Mathf.Clamp(60, min, max));

            _unlimitedIndex = _presets.Count; // last notch is unlimited
        }

        protected override void OnSetValue(SettingsData settings)
        {
            Slider.value = settings.TargetFrameRate > 0
                ? FindClosestIndex(settings.TargetFrameRate)
                : _unlimitedIndex;
        }

        // The saved value may not match a preset (old settings version,
        // manual edit); pick the nearest instead of resetting to the start.
        private int FindClosestIndex(int fps)
        {
            int bestIndex = 0;
            int bestDelta = int.MaxValue;

            for (int i = 0; i < _presets.Count; i++)
            {
                int delta = Mathf.Abs(_presets[i] - fps);
                if (delta >= bestDelta) continue;
                bestDelta = delta;
                bestIndex = i;
            }
            return bestIndex;
        }

        protected override void OnWriteValue(ref SettingsData settings)
        {
            int index = Mathf.Clamp(Mathf.RoundToInt(Slider.value), 0, _unlimitedIndex);
            settings.TargetFrameRate = index >= _unlimitedIndex ? 0 : _presets[index];
        }

        public void ApplyDependencies(in SettingsData draft)
        {
            Initialize();
            Slider.interactable = !draft.VSync;
        }

        private void OnDestroy()
        {
            if (Slider != null) Slider.onValueChanged.RemoveAllListeners();
        }
    }
}