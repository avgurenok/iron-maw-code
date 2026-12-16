using System;

namespace Avgurenok.API
{
    /// <summary>
    /// Whether the game may send error reports and play statistics. The answer is kept on this device;
    /// turning it off stops every backend at once, turning it on brings them all back.
    /// </summary>
    public interface IAnalyticsConsentService : IService
    {
        AnalyticsConsent Consent { get; }
        bool IsGranted { get; }

        /// <summary>The notice should be shown: once per launch, unless a dev flag hides it.</summary>
        bool ShouldAskThisLaunch { get; }

        /// <summary>Saves the answer and applies it to all backends; also counts as this launch's answer.</summary>
        void SetConsent(bool granted);

        event Action<bool> OnConsentChanged;
    }
}
