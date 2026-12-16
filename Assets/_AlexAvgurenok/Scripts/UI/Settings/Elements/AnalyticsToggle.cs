using Avgurenok.API;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>"SEND REPORTS" checkbox: on APPLY switches Sentry and GameAnalytics fully on or off.</summary>
    [RequireComponent(typeof(Toggle))]
    public class AnalyticsToggle : SettingsUIElementBase, ISettingsUICommittable
    {
        private Toggle _toggle;

        protected override void OnInitialize()
        {
            _toggle = GetComponent<Toggle>();
            _toggle.onValueChanged.AddListener(_ => RaiseUserChanged());
        }

        // Re-read on every form open (and after a revert): the notice may have changed the answer meanwhile.
        protected override void OnSetValue(SettingsData settings) =>
            _toggle.isOn = ServiceLocator.TryResolve(out IAnalyticsConsentService consent) && consent.IsGranted;

        // Not part of SettingsData: the answer has its own store, see Commit.
        protected override void OnWriteValue(ref SettingsData settings) { }

        public void Commit()
        {
            if (!ServiceLocator.TryResolve(out IAnalyticsConsentService consent))
            {
                Debug.LogError("[AnalyticsToggle] IAnalyticsConsentService is not registered: the reports switch was not applied.", this);
                return;
            }
            if (_toggle.isOn != consent.IsGranted) consent.SetConsent(_toggle.isOn);
        }

        private void OnDestroy()
        {
            if (_toggle != null) _toggle.onValueChanged.RemoveAllListeners();
        }
    }
}
