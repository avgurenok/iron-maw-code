using GameAnalyticsSDK;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Idempotent setup of the SDK's own settings asset (Assets/Resources/GameAnalytics/Settings.asset: the SDK
    /// loads it from Resources and can't be pointed elsewhere). Keys are NOT stored there: GameAnalyticsBackend
    /// injects the dev or release pair from Settings/Services/AnalyticsSettings.asset at runtime.
    /// </summary>
    public static class GameAnalyticsSettingsSetup
    {
        private static readonly RuntimePlatform[] Platforms =
        {
            RuntimePlatform.WebGLPlayer,
            RuntimePlatform.WindowsPlayer,
            RuntimePlatform.OSXPlayer,
            RuntimePlatform.LinuxPlayer,
        };

        [MenuItem("IRON MAW/Analytics/Setup GameAnalytics Settings")]
        public static void Setup()
        {
            // Creates the asset in Resources/GameAnalytics when it is missing.
            var settings = GameAnalytics.SettingsGA;
            if (settings == null)
            {
                Debug.LogError("[GameAnalyticsSettingsSetup] The SDK could not load or create its settings asset.");
                return;
            }

            foreach (RuntimePlatform platform in Platforms)
                if (!settings.Platforms.Contains(platform))
                    settings.AddPlatform(platform);

            // Errors go to Sentry; the SDK's own capture would duplicate them and eat its 10-per-launch quota.
            settings.SubmitErrors = false;
            // Its info lines would flood the console, and every console line is uploaded to Sentry on the web.
            settings.InfoLogEditor = false;
            settings.InfoLogBuild = false;
            settings.VerboseLogBuild = false;
            settings.UseManualSessionHandling = false;

            // Dimension 01 = crew size; the SDK rejects values missing from this list.
            settings.CustomDimensions01 = new System.Collections.Generic.List<string>(Avgurenok.API.AnalyticsDimensions.CrewSizes);

            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
            Debug.Log($"[GameAnalyticsSettingsSetup] Done: {settings.Platforms.Count} platforms, error capture off, info logs off.");
        }
    }
}
