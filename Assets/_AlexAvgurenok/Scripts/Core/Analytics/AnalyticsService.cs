using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// Facade over every off-device reporting backend (Sentry log upload, GameAnalytics statistics) and the
    /// player's consent for them. Gameplay tracks through IAnalyticsService only; the settings toggle and the
    /// start-up notice go through IAnalyticsConsentService. Add a backend by adding a class to the list.
    /// Until the first answer nothing leaves the device: GameAnalytics is not initialized and the web log
    /// upload holds its lines.
    /// </summary>
    public sealed class AnalyticsService : IAnalyticsService, IAnalyticsConsentService, IInitializable
    {
        private const string ConsentKey = "Analytics_Consent";

        private readonly bool _skipNotice;
        private readonly IAnalyticsBackend[] _backends;
        private readonly List<IAnalyticsEventSink> _sinks = new();

        private readonly bool _editorBlocked;
        private readonly bool _editorForced;
        private bool _answeredThisLaunch;

        public bool IsInitialized { get; private set; }
        public AnalyticsConsent Consent { get; private set; }
        public bool IsGranted => Consent == AnalyticsConsent.Granted;
        public bool ShouldAskThisLaunch => !_skipNotice && !_editorBlocked && !_editorForced && !_answeredThisLaunch;

        public bool IsTracking
        {
            get
            {
                foreach (IAnalyticsEventSink sink in _sinks)
                    if (sink.IsRunning) return true;
                return false;
            }
        }

        public event Action<bool> OnConsentChanged;

        /// <param name="skipNotice">Dev flag: no notice; an unanswered device then counts as consent for this run.</param>
        /// <param name="allowInEditor">Dev flag: in the Editor analytics is otherwise hard-off; with it on the Editor counts as consented, no notice.</param>
        public AnalyticsService(bool skipNotice, bool allowInEditor)
        {
            _skipNotice = skipNotice;
#if UNITY_EDITOR
            _editorBlocked = !allowInEditor;
            _editorForced = allowInEditor;
#endif
            _backends = new IAnalyticsBackend[] { new SentryLogBackend(), new GameAnalyticsBackend() };
            foreach (IAnalyticsBackend backend in _backends)
                if (backend is IAnalyticsEventSink sink) _sinks.Add(sink);
        }

        public void Initialize()
        {
            if (IsInitialized) return;
            IsInitialized = true;

            if (_editorBlocked)
            {
                Consent = AnalyticsConsent.Denied; // in memory only, never saved
                Debug.Log("[Analytics] Editor: analytics is hard-off (enable 'Analytics In Editor' in DevLaunchSettings to test).");
                return;
            }
            if (_editorForced)
            {
                Consent = AnalyticsConsent.Granted;
                Debug.Log("[Analytics] Editor: analytics forced ON by DevLaunchSettings (not saved).");
                ApplyToBackends(true);
                return;
            }

            Consent = LoadConsent();
            if (Consent != AnalyticsConsent.Unknown)
                ApplyToBackends(IsGranted);
            else if (_skipNotice)
            {
                Debug.Log("[Analytics] Notice skipped by DevLaunchSettings: reports on for this run (not saved).");
                ApplyToBackends(true);
            }
            else
                Debug.Log("[Analytics] No answer on this device yet: nothing is sent until the notice is answered.");
        }

        public void SetConsent(bool granted)
        {
            if (_editorBlocked || _editorForced) return; // Editor state is dictated by the dev flag
            _answeredThisLaunch = true;
            var consent = granted ? AnalyticsConsent.Granted : AnalyticsConsent.Denied;
            bool changed = consent != Consent;
            Consent = consent;
            PlayerPrefs.SetInt(ConsentKey, (int)consent);
            PlayerPrefs.Save();

            // Applied even when unchanged: a skipped notice may have run the backends on an unsaved answer.
            ApplyToBackends(granted);
            if (changed) OnConsentChanged?.Invoke(granted);
        }

        public void SetCrewSize(int players)
        {
            if (_editorBlocked) return;
            string value = AnalyticsDimensions.CrewSize(players);
            foreach (IAnalyticsEventSink sink in _sinks) sink.SetCrewDimension(value);
        }

        public void TrackDesign(string eventId)
        {
            if (_editorBlocked) return;
            if (!Validate(eventId, nameof(eventId))) return;
            foreach (IAnalyticsEventSink sink in _sinks) sink.Design(eventId, null);
        }

        public void TrackDesign(string eventId, float value)
        {
            if (_editorBlocked) return;
            if (!Validate(eventId, nameof(eventId))) return;
            foreach (IAnalyticsEventSink sink in _sinks) sink.Design(eventId, value);
        }

        public void TrackProgression(AnalyticsProgressionStatus status, string stage, string subStage = null, string detail = null)
        {
            if (_editorBlocked || !Validate(stage, nameof(stage))) return;
            foreach (IAnalyticsEventSink sink in _sinks) sink.Progression(status, null, stage, subStage, detail);
        }

        public void TrackProgression(AnalyticsProgressionStatus status, int score, string stage, string subStage = null, string detail = null)
        {
            if (_editorBlocked || !Validate(stage, nameof(stage))) return;
            foreach (IAnalyticsEventSink sink in _sinks) sink.Progression(status, score, stage, subStage, detail);
        }

        public void TrackResource(AnalyticsResourceFlow flow, string currency, float amount, string itemType, string itemId)
        {
            if (_editorBlocked || !Validate(currency, nameof(currency)) || !Validate(itemType, nameof(itemType)) || !Validate(itemId, nameof(itemId))) return;
            foreach (IAnalyticsEventSink sink in _sinks) sink.Resource(flow, currency, amount, itemType, itemId);
        }

        private void ApplyToBackends(bool enabled)
        {
            foreach (IAnalyticsBackend backend in _backends)
                backend.SetEnabled(enabled);
            Debug.Log($"[Analytics] Reports {(enabled ? "ON" : "OFF")} ({Describe()}).");
        }

        private string Describe()
        {
            var parts = new string[_backends.Length];
            for (int i = 0; i < _backends.Length; i++)
                parts[i] = $"{_backends[i].Name}: {(_backends[i].IsRunning ? "sending" : "idle")}";
            return string.Join(", ", parts);
        }

        private static AnalyticsConsent LoadConsent()
        {
            int stored = PlayerPrefs.GetInt(ConsentKey, (int)AnalyticsConsent.Unknown);
            return Enum.IsDefined(typeof(AnalyticsConsent), stored) ? (AnalyticsConsent)stored : AnalyticsConsent.Unknown;
        }

        // A bad id is a programming error: loud in the log, never thrown into gameplay.
        private static bool Validate(string value, string what)
        {
            if (!string.IsNullOrWhiteSpace(value)) return true;
            Debug.LogError($"[Analytics] Event dropped: empty {what}.");
            return false;
        }
    }
}
