using UnityEngine;

namespace Avgurenok.API
{
    [System.Serializable]
    public struct SettingsData
    {
        public int SettingsVersion;
        public FullScreenMode ScreenMode;
        public int ResolutionWidth;
        public int ResolutionHeight;
        public bool VSync;
        public int TargetFrameRate;
        public float MouseSensitivity;
        public float MasterVolume;
        public float MusicVolume;
    }
}