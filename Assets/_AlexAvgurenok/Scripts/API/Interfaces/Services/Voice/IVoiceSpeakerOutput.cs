using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>How a voice sounds: dry, with train-car echo, through a severed link, or out of a loudspeaker's horns.</summary>
    public enum VoiceRoute
    {
        Dry = 0,
        TrainEcho = 1,
        Severed = 2,
        /// <summary>
        /// Carrier loudspeaker: Anchor pose = horn mouth (forward = horn axis). The output itself applies the megaphone
        /// colour, long range, air absorption, horn directivity, echoes and sound travel delay toward the local listener.
        /// </summary>
        Loudspeaker = 3,
    }

    /// <summary>
    /// Output of one remote voice: what it can be colored with, without knowing the engine. Policy (what to enable
    /// based on player positions) is decided by Gameplay (VoicePlayerAudioLink); the voice backend in Core executes it.
    ///
    /// The layer exists because on desktop voice goes AudioSource -> AudioMixer (mixer groups + AudioLowPassFilter),
    /// while on web Photon plays voice into its own browser AudioContext, bypassing Unity, so the same three axes
    /// are native Web Audio nodes (Biquad, Convolver, Panner).
    ///
    /// Objects are pooled: LobbyPlayerId changes when the backend rebinds the output to another speaker. Empty = idle.
    /// </summary>
    public interface IVoiceSpeakerOutput
    {
        /// <summary>Speaker's LobbyPlayerId (from the voice stream UserData). Empty = idle.</summary>
        string LobbyPlayerId { get; }

        /// <summary>Voice is actually sounding right now (not silence/VAD pause).</summary>
        bool IsPlaying { get; }

        /// <summary>Transform to move with the speaker when the voice is spatial.</summary>
        Transform Anchor { get; }

        /// <summary>0 = voice "in the head" (lobby, menu), 1 = fully 3D from the Anchor.</summary>
        void SetSpatialBlend(float blend01);

        void SetRoute(VoiceRoute route);

        /// <summary>Low-pass cutoff (occlusion). The output smooths the transition itself.</summary>
        void SetLowpass(float cutoffHz, float transitionSeconds);

        /// <summary>False silences this voice for the local listener (a dead speaker heard by the living).</summary>
        void SetAudible(bool audible);
    }
}
