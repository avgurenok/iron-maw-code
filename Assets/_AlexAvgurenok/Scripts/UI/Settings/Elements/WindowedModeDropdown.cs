using Avgurenok.API;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using Avgurenok.Gameplay;

namespace Avgurenok.UI
{
    [RequireComponent(typeof(TMP_Dropdown))]
    public class WindowedModeDropdown : SettingsUIElementBase
    {
        public TMP_Dropdown Dropdown { get; private set; }

        private readonly List<FullScreenMode> _modes = new();

        protected override void OnInitialize()
        {
            Dropdown = GetComponent<TMP_Dropdown>();
            BuildModeList();

            Dropdown.ClearOptions();
            Dropdown.AddOptions(BuildLabels());
            Dropdown.onValueChanged.AddListener(_ => RaiseUserChanged());
        }

        // MaximizedWindow exists only on macOS; elsewhere its behavior is undefined,
        // so it is left out of the list.
        private void BuildModeList()
        {
            _modes.Clear();
            _modes.Add(FullScreenMode.FullScreenWindow);
            _modes.Add(FullScreenMode.ExclusiveFullScreen);
            _modes.Add(FullScreenMode.Windowed);

            if (Application.platform == RuntimePlatform.OSXPlayer || Application.platform == RuntimePlatform.OSXEditor)
                _modes.Add(FullScreenMode.MaximizedWindow);
        }

        private List<string> BuildLabels()
        {
            var labels = new List<string>(_modes.Count);
            foreach (FullScreenMode mode in _modes) labels.Add(ToLabel(mode));
            return labels;
        }

        private static string ToLabel(FullScreenMode mode) => mode switch
        {
            FullScreenMode.FullScreenWindow => Loc.T("BORDERLESS"),
            FullScreenMode.ExclusiveFullScreen => Loc.T("FULLSCREEN"),
            FullScreenMode.Windowed => Loc.T("WINDOWED"),
            FullScreenMode.MaximizedWindow => Loc.T("MAXIMIZED"),
            _ => mode.ToString().ToUpperInvariant()
        };

        protected override void OnSetValue(SettingsData settings)
        {
            int index = _modes.IndexOf(settings.ScreenMode);
            if (index < 0) index = 0; // saved mode is unavailable on this platform

            Dropdown.value = index;
            Dropdown.RefreshShownValue();
        }

        protected override void OnWriteValue(ref SettingsData settings)
        {
            if (DisplayResolutionValidator.BrowserOwnsWindow) return; // the browser owns the window; the line is hidden
            if (_modes.Count == 0) return;
            settings.ScreenMode = _modes[Mathf.Clamp(Dropdown.value, 0, _modes.Count - 1)];
        }

        private void OnDestroy()
        {
            if (Dropdown != null) Dropdown.onValueChanged.RemoveAllListeners();
        }
    }
}