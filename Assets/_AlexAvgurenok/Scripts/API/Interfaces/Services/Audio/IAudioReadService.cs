using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>Read-only queries against the audio system — no state mutation.
    /// 
    /// AudioMixer group hierarchy («MainAudioMixer»):
    /// 
    /// Master
    /// ├─ WorldBus              — diegetic world audio bus
    /// │  ├─ SFX                — general environment/interaction one-shots
    /// │  └─ TrainAmbient       — train engine/mechanical loop layer
    /// ├─ BodyBus                — player/creature-attached audio bus
    /// │  ├─ BodySFX            — footsteps, breathing, held-item sounds
    /// │  └─ MonsterSFX         — creature vocalizations/attacks
    /// ├─ Void                  — VoidHorizon dread layer (heartbeat, sub-bass drone, phantom pulses)
    /// ├─ Music                 — score/stingers
    /// ├─ UI                    — menu/interface sounds
    /// └─ VoiceChat              — player voice (voice backend: none yet, Photon Voice planned)
    ///    ├─ VoiceDry           — unprocessed, close-range speech
    ///    ├─ VoiceTrainEcho     — reverb-routed speech (on-train reflection space)
    ///    └─ VoiceSevered       — occluded/muffled speech (cross-space, low-pass filtered)
    ///    
    /// </summary>
    public interface IAudioReadService : IService
    {
        AudioClip GetSFX(SFXType type);

        /// <summary>
        /// The game SFX bank (Addressable, downloaded at boot) is loaded, or this machine gave up on it after repeated
        /// failures. The host loads Game only once every machine is settled (GameSfxGate).
        /// </summary>
        bool IsGameSfxSettled { get; }
    }
}