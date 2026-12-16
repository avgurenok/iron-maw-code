using System;

namespace Avgurenok.API
{
    /// <summary>
    /// Local voice mixer (not networked, not persisted across sessions). Resolves LobbyPlayerId to a voice id via IPlayerRegistry.
    /// </summary>
    public interface IVoiceMixerService : IService, IRuntimable
    {
        /// <summary>true = mic fully off. An honest toggle with no intermediate values.</summary>
        void SetLocalMicMuted(bool muted);
        bool IsLocalMicMuted();

        /// <summary>Fires on ANY change to your own mute, from a UI click or a hotkey.</summary>
        event Action<bool> OnLocalMicMuteChanged;

        /// <summary>Desired volume for a player by LobbyPlayerId. Applied immediately if the speaker is in the session, otherwise when they appear.</summary>
        void SetRemoteVolume(string lobbyPlayerId, float value01);
        float GetRemoteVolume(string lobbyPlayerId);

        /// <summary>Resets all local settings. Call when returning to MainMenu or creating a new lobby.</summary>
        void ResetForNewSession();
    }
}