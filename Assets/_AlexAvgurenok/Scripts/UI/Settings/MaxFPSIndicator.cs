using Avgurenok.API;
using TMPro;
using UnityEngine;
using Avgurenok.Gameplay;

namespace Avgurenok.UI
{
    // Right side of the MAX FPS row. Shows the number plus the reason it may not
    // be honored: VSync, unlimited, or the desktop compositor.
    [RequireComponent(typeof(TextMeshProUGUI))]
    public class MaxFPSIndicator : MonoBehaviour, ISettingsUIDependent
    {
        [Tooltip("In borderless without VSync the desktop compositor presents frames at the display rate, so unlimited is often unreachable. Enable if players report 'unlimited doesn't work'.")]
        [SerializeField] private bool _warnAboutDesktopCompositor = true;

        private TextMeshProUGUI _text;

        private void Awake() => _text = GetComponent<TextMeshProUGUI>();

        public void ApplyDependencies(in SettingsData draft)
        {
            if (_text == null) _text = GetComponent<TextMeshProUGUI>();
            _text.text = BuildText(in draft);
        }

        private string BuildText(in SettingsData draft)
        {
            if (draft.VSync)
            {
                int hz = GetDisplayRefreshRate();
                return hz > 0 ? Loc.F("VSYNC · {0}", hz) : Loc.T("VSYNC");
            }

            if (draft.TargetFrameRate <= 0)
                return IsCompositorPresenting(draft.ScreenMode) && _warnAboutDesktopCompositor
                    ? Loc.T("UNLIMITED")
                    : Loc.T("UNLIMITED");

            return draft.TargetFrameRate.ToString();
        }

        // Screen.currentResolution can return garbage on unusual setups;
        // showing no number beats showing a wrong one.
        private static int GetDisplayRefreshRate()
        {
            double value = Screen.currentResolution.refreshRateRatio.value;
            if (double.IsNaN(value) || value <= 0d || value > 1000d) return 0;
            return Mathf.RoundToInt((float)value);
        }

        private static bool IsCompositorPresenting(FullScreenMode mode)
        {
            if (Application.platform != RuntimePlatform.WindowsPlayer
                && Application.platform != RuntimePlatform.WindowsEditor) return false;

            return mode is FullScreenMode.FullScreenWindow or FullScreenMode.MaximizedWindow;
        }
    }
}