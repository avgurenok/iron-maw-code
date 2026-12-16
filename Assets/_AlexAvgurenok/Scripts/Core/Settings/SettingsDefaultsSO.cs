using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Core
{
    [CreateAssetMenu(fileName = "SettingsDefaults", menuName = "Scriptable Objects/SettingsDefaults")]
    public class SettingsDefaultsSO : ScriptableObject
    {
        [Header("⚠️ FORCED RESET")]
        [Tooltip("Increment by 1 to force-reset every player's settings on next launch. " +
                 "Do this ONLY when SettingsData fields or the defaults below change. " +
                 "Regular patches leave it alone. Never decrease it.")]
        public int SettingsVersion = 3;

        [Header("Display")]
        public FullScreenMode ScreenMode = FullScreenMode.FullScreenWindow;
        [Tooltip("Default resolution comes from the display, not the field below. Disable only for debugging.")]
        public bool UseNativeResolution = true;
        public Vector2Int FallbackResolution = new Vector2Int(1920, 1080);

        [Header("Performance")]
        public bool VSync = true;
        public int MaxFPS = 60;

        [Header("Input & Audio")]
        public float MouseSensitivity = 1.0f;
        public float MasterVolume = 1.0f;
        public float MusicVolume = 0.3f;

        public SettingsData GetCopy()
        {
            Vector2Int resolution = UseNativeResolution
                ? DisplayResolutionValidator.GetNativeResolution()
                : FallbackResolution;

            return new SettingsData
            {
                SettingsVersion = SettingsVersion,
                ScreenMode = ScreenMode,
                ResolutionWidth = resolution.x,
                ResolutionHeight = resolution.y,
                VSync = VSync,
                TargetFrameRate = MaxFPS,
                MouseSensitivity = MouseSensitivity,
                MasterVolume = MasterVolume,
                MusicVolume = MusicVolume
            };
        }
    }
}