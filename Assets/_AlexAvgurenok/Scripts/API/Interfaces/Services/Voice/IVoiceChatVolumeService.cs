using System;

namespace Avgurenok.API
{
    /// <summary>
    /// Session-scoped master volume for the VoiceChat mixer group. Never persisted —
    /// always resets to unity gain (0 dB) via ResetForNewSession(), called from LobbyManager
    /// alongside the other per-session resets.
    /// </summary>
    public interface IVoiceChatVolumeService : IService, IRuntimable
    {
        event Action<float> OnVoiceChatVolumeChanged;

        /// <summary>Current normalized value (0..1), where 0.75 = 0 dB / unity gain.</summary>
        float GetVoiceChatVolumeNormalized();

        void SetVoiceChatVolumeNormalized(float value01);

        void ResetForNewSession();
    }
}