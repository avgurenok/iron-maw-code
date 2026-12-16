using Avgurenok.API;
using Avgurenok.Gameplay;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// GameAnalytics keys. Editor and Development builds report to the Dev game, release builds to the Release
    /// game, so playtests never pollute the real retention and funnels. The keys ship in the client anyway
    /// (GameAnalytics has no server-side secret), so keeping them in an asset is fine.
    /// </summary>
    [CreateAssetMenu(fileName = "AnalyticsSettings", menuName = "Scriptable Objects/AnalyticsSettings")]
    public class AnalyticsSettingsSO : PreloadedSettings<AnalyticsSettingsSO>
    {
        [System.Serializable]
        public struct GameKeys
        {
            public string GameKey;
            public string SecretKey;

            public bool IsValid => !string.IsNullOrWhiteSpace(GameKey) && !string.IsNullOrWhiteSpace(SecretKey);
        }

        [Header("GameAnalytics")]
        [Tooltip("Game 'IRON MAW Dev': Editor and Development builds.")]
        [SerializeField] private GameKeys _devKeys;
        [Tooltip("Game 'IRON MAW Release': non-development builds.")]
        [SerializeField] private GameKeys _releaseKeys;

        public GameKeys ActiveKeys => DevBuild.IsEnabled ? _devKeys : _releaseKeys;
    }
}
