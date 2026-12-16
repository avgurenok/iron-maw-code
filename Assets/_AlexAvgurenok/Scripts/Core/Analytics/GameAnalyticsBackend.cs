using Avgurenok.API;
using GameAnalyticsSDK;
using System;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// GameAnalytics play statistics. The SDK is initialized only after the first consent (never before), and
    /// can't be uninitialized, so turning reports off later just stops event submission.
    /// Errors stay with Sentry: the SDK's own error capture is off in Resources/GameAnalytics/Settings
    /// (IRON MAW -> Analytics -> Setup GameAnalytics Settings). The SDK sends nothing from the Editor platform,
    /// so this backend stays idle there.
    /// </summary>
    internal sealed class GameAnalyticsBackend : IAnalyticsEventSink
    {
        private bool _initialized;
        private bool _enabled;
        private string _crewDimension;

        public string Name => "GameAnalytics";
        public bool IsRunning => _initialized && _enabled;

        public void SetEnabled(bool enabled)
        {
            _enabled = enabled;
            if (enabled && !_initialized)
            {
                TryInitialize();
                return;
            }
            if (!_initialized) return;

            try { GameAnalytics.SetEnabledEventSubmission(enabled); }
            catch (Exception ex) { Debug.LogError($"[GameAnalyticsBackend] Switching event submission to {enabled} failed: {ex}"); }
        }

        private void TryInitialize()
        {
            if (Application.isEditor)
            {
                Debug.Log("[GameAnalyticsBackend] Editor: the SDK does not send from the Editor, staying idle.");
                return;
            }

            try
            {
                var settings = GameAnalytics.SettingsGA;
                int platform = settings != null ? settings.Platforms.IndexOf(Application.platform) : -1;
                if (platform < 0)
                {
                    Debug.LogWarning($"[GameAnalyticsBackend] {Application.platform} is not in the GameAnalytics settings: no statistics on this platform.");
                    return;
                }

                AnalyticsSettingsSO.GameKeys keys = AnalyticsSettingsSO.Instance.ActiveKeys;
                if (!keys.IsValid)
                {
                    Debug.LogError($"[GameAnalyticsBackend] No GameAnalytics keys for this build type (dev={DevBuild.IsEnabled}) in AnalyticsSettings.");
                    return;
                }

                GameAnalyticsSDK.Setup.Settings.UpdateKeys(platform, keys.GameKey, keys.SecretKey);
                GameAnalytics.SetBuildAllPlatforms(Application.version);
                GameAnalytics.EnableAdvertisingIdTracking(false);

                // The SDK wants its component alive before Initialize (it drives sessions and the main thread queue).
                // Exact name: the web jslib calls back with SendMessage("GameAnalytics", ...).
                var go = new GameObject("GameAnalytics");
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.AddComponent<GameAnalytics>();

                RouteThroughRelay();
                GameAnalytics.Initialize();
                _initialized = true;
                ApplyCrewDimension();
                Debug.Log($"[GameAnalyticsBackend] Initialized for {Application.platform}, build {Application.version}, {(DevBuild.IsEnabled ? "dev" : "release")} game.");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[GameAnalyticsBackend] Initialization failed, no statistics this session: {ex}");
            }
        }

        // Cloudflare Worker (Tools/LogRelay, /g/ route): api.gameanalytics.com is blocked on some networks.
        private const string RelayBaseUrl = "https://maw-relay.og-elay.workers.dev/g";

#if UNITY_WEBGL && !UNITY_EDITOR
        [System.Runtime.InteropServices.DllImport("__Internal")] private static extern int IronMawStats_Route(string baseUrl);

        private static void RouteThroughRelay()
        {
            if (IronMawStats_Route(RelayBaseUrl) != 1)
                Debug.LogError("[GameAnalyticsBackend] Relay route failed; statistics go to the vendor host directly.");
        }
#else
        private static void RouteThroughRelay() { }
#endif

        public void SetCrewDimension(string value)
        {
            _crewDimension = value;
            if (_initialized) ApplyCrewDimension();
        }

        private void ApplyCrewDimension()
        {
            if (string.IsNullOrEmpty(_crewDimension)) return;
            try { GameAnalytics.SetCustomDimension01(_crewDimension); }
            catch (Exception ex) { Debug.LogError($"[GameAnalyticsBackend] Custom dimension 01 '{_crewDimension}' failed: {ex}"); }
        }

        public void Design(string eventId, float? value)
        {
            if (!IsRunning) return;
            try
            {
                if (value.HasValue) GameAnalytics.NewDesignEvent(eventId, value.Value);
                else GameAnalytics.NewDesignEvent(eventId);
            }
            catch (Exception ex) { Debug.LogError($"[GameAnalyticsBackend] Design event '{eventId}' failed: {ex}"); }
        }

        public void Progression(AnalyticsProgressionStatus status, int? score, string stage, string subStage, string detail)
        {
            if (!IsRunning) return;
            try
            {
                GAProgressionStatus gaStatus = ToGa(status);
                bool hasSub = !string.IsNullOrEmpty(subStage);
                bool hasDetail = hasSub && !string.IsNullOrEmpty(detail);
                if (score.HasValue)
                {
                    if (hasDetail) GameAnalytics.NewProgressionEvent(gaStatus, stage, subStage, detail, score.Value);
                    else if (hasSub) GameAnalytics.NewProgressionEvent(gaStatus, stage, subStage, score.Value);
                    else GameAnalytics.NewProgressionEvent(gaStatus, stage, score.Value);
                }
                else
                {
                    if (hasDetail) GameAnalytics.NewProgressionEvent(gaStatus, stage, subStage, detail);
                    else if (hasSub) GameAnalytics.NewProgressionEvent(gaStatus, stage, subStage);
                    else GameAnalytics.NewProgressionEvent(gaStatus, stage);
                }
            }
            catch (Exception ex) { Debug.LogError($"[GameAnalyticsBackend] Progression event '{stage}' failed: {ex}"); }
        }

        public void Resource(AnalyticsResourceFlow flow, string currency, float amount, string itemType, string itemId)
        {
            if (!IsRunning) return;
            try
            {
                var gaFlow = flow == AnalyticsResourceFlow.Source ? GAResourceFlowType.Source : GAResourceFlowType.Sink;
                GameAnalytics.NewResourceEvent(gaFlow, currency, amount, itemType, itemId);
            }
            catch (Exception ex) { Debug.LogError($"[GameAnalyticsBackend] Resource event '{currency}/{itemId}' failed: {ex}"); }
        }

        private static GAProgressionStatus ToGa(AnalyticsProgressionStatus status) => status switch
        {
            AnalyticsProgressionStatus.Start => GAProgressionStatus.Start,
            AnalyticsProgressionStatus.Complete => GAProgressionStatus.Complete,
            AnalyticsProgressionStatus.Fail => GAProgressionStatus.Fail,
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
        };
    }
}
