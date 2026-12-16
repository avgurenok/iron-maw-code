using Avgurenok.Gameplay;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>
    /// Build-level cheat policy: whether cheats reach release (non-development) builds. Editor and Development
    /// Builds always have them. Turn off before shipping a public alpha.
    /// Asset: Settings/CheatSettings (Preloaded Assets of Player Settings and every Web Build Profile).
    /// </summary>
    [CreateAssetMenu(fileName = "CheatSettings", menuName = "IRON MAW/Cheat Settings")]
    public class CheatSettingsSO : PreloadedSettings<CheatSettingsSO>
    {
        [Tooltip("On: cheats (console, browser cheat(), inspector commands) also work in release builds. Off: release builds refuse every cheat.")]
        [SerializeField] private bool _allowInReleaseBuilds;

        public bool AllowInReleaseBuilds => _allowInReleaseBuilds;
    }
}
