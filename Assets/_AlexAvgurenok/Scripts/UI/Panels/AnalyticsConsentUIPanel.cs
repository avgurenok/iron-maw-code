using Avgurenok.API;
using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>
    /// Reports notice slip: error reports (Sentry) and play statistics (GameAnalytics). The big first line
    /// agrees and Enter does the same, so a player in a hurry is through in one press; the small faded line
    /// below declines. No cancel: Esc does nothing here, the player picks one of the two.
    /// </summary>
    public class AnalyticsConsentUIPanel : UIPanel
    {
        [SerializeField, RequiredValue] private Button _agreeButton;
        [SerializeField, RequiredValue] private Button _declineButton;

        private readonly Lazy<IAnalyticsConsentService> _consent = new(() => ServiceLocator.Resolve<IAnalyticsConsentService>());

        protected override void OnInitialize()
        {
            _agreeButton.onClick.AddListener(() => Answer(true));
            _declineButton.onClick.AddListener(() => Answer(false));
        }

        private void OnDestroy()
        {
            if (_agreeButton != null) _agreeButton.onClick.RemoveAllListeners();
            if (_declineButton != null) _declineButton.onClick.RemoveAllListeners();
        }

        private void Update()
        {
            var keyboard = Keyboard.current;
            if (keyboard == null) return;
            if (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame)
                Answer(true);
        }

        private void Answer(bool granted)
        {
            if (!gameObject.activeInHierarchy) return;
            _consent.Value.SetConsent(granted);
            RequestClose();
        }
    }
}
