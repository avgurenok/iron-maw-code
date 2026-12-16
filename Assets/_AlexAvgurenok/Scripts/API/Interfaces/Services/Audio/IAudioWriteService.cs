using UnityEngine;
using UnityEngine.Audio;

namespace Avgurenok.API
{
    /// <summary>
    /// Which mixer bus a positional SFX call is routed to.
    ///
    /// World: regular SFX bus; obeys snapshots, ducks and distance attenuation ("train warmth"). Default for
    /// anything that sounds from the world: footsteps, items, machinery, ambience.
    ///
    /// Body: dry player-body bus (breathing, ear pops, flesh sounds, event signatures). Deliberately survives
    /// world attenuation: the world may go silent, the body may not, and the effect relies on that contrast.
    ///
    /// Monster: also outside attenuation, but a separate group so monsters can get their own effects later
    /// without touching player breathing. Split now to avoid re-routing every call site later.
    ///
    /// No bus other than World may be a child of SFX, or the parent attenuation silently applies anyway.
    /// Values are explicit and append-only: Unity serializes enums by index.
    /// </summary>
    public enum SFXBus
    {
        World = 0,
        Monster = 1,
        Body = 2,
    }

    /// <summary>
    /// Per-call overrides for a single positional SFX: distance falloff, optional low-pass
    /// occlusion, optional forced 2D, optional pitch. Unity's AddComponent default
    /// (min=1, max=500, Logarithmic) makes sounds nearly silent right past minDistance — fine
    /// for a gunshot, terrible for "is that a teammate or not". Pass this to widen the audible
    /// range for gameplay-critical cues like footsteps.
    /// </summary>
    public readonly struct SFXRolloff
    {
        public readonly float MinDistance;
        public readonly float MaxDistance;
        public readonly AudioRolloffMode Mode;

        /// <summary>
        /// Null = leave the source's low-pass filter untouched/absent — most SFX don't
        /// need one. Set this when the source is muffled (e.g. through a train hull) so
        /// the pool applies/clears an AudioLowPassFilter for this one-shot instantly —
        /// no tween, since one-shots are too short for a fade to read as meaningful.
        /// </summary>
        public readonly float? LowPassCutoffHz;

        /// <summary>
        /// Null = leave the pool's default spatialBlend (3D for the SFX pool). Set to 0f
        /// to force this one-shot/loop to play as pure 2D (no distance falloff, no panning) —
        /// e.g. global stingers or screen-space cues fired through PlaySFX instead of UI sounds.
        /// Pooled sources are shared, so this is always re-applied explicitly on every Play call
        /// (see SourcePool.ApplyRolloff) — a 2D call never leaks into the next 3D call on reuse.
        /// </summary>
        public readonly float? SpatialBlend;

        /// <summary>
        /// Null = 1.0. Set it here rather than mutating source.pitch after Play: pooled sources are
        /// shared, and a pitch written from outside leaks into the next unrelated sound on that slot.
        /// The pool also uses it to compute the real playback length before releasing the source.
        /// </summary>
        public readonly float? Pitch;

        /// <summary>
        /// Null = 0f, i.e. Doppler OFF, the project-wide default on purpose: the train moves both sources and the
        /// listener via TrainRelativeSync, and Unity derives listener velocity from position deltas, so any frame
        /// jitter becomes an audible pitch jump. Use >0 only for a source that truly flies past the player in WORLD
        /// space and is not attached to the train (projectile, passing creature).
        /// </summary>
        public readonly float? DopplerLevel;

        public SFXRolloff(float minDistance, float maxDistance, AudioRolloffMode mode = AudioRolloffMode.Linear,
            float? lowPassCutoffHz = null, float? spatialBlend = null, float? pitch = null, float? dopplerLevel = null)
        {
            MinDistance = minDistance;
            MaxDistance = maxDistance;
            Mode = mode;
            LowPassCutoffHz = lowPassCutoffHz;
            SpatialBlend = spatialBlend;
            Pitch = pitch;
            DopplerLevel = dopplerLevel;
        }

        /// <summary>Unity's own AddComponent default — used to reset a pooled source between calls.</summary>
        public static SFXRolloff Default => new(1f, 500f, AudioRolloffMode.Logarithmic);

        /// <summary>Shorthand for a 2D one-shot/loop through the (normally 3D) SFX pool — no distance falloff, no panning.</summary>
        public static SFXRolloff TwoD => new(1f, 500f, AudioRolloffMode.Logarithmic, spatialBlend: 0f);

        /// <summary>Copy of this rolloff with a pitch override — keeps call sites to one line.</summary>
        public SFXRolloff WithPitch(float pitch) =>
            new(MinDistance, MaxDistance, Mode, LowPassCutoffHz, SpatialBlend, pitch, DopplerLevel);

        /// <summary>Deliberately enables Doppler for ONE call. Not for anything attached to the train.</summary>
        public SFXRolloff WithDoppler(float dopplerLevel) =>
            new(MinDistance, MaxDistance, Mode, LowPassCutoffHz, SpatialBlend, Pitch, dopplerLevel);
    }

    /// <summary>Every action that plays, stops, or mutates audio state.</summary>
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
    public interface IAudioWriteService : IService
    {
        // ── Music ────────────────────────────────────────────────────────────
        void PlayMusic(MusicType type);
        void PlayMusic(MusicType type, float targetVolume);
        void StopMusic();
        void SetMusicPaused(bool paused);

        /// <summary>Plays a random Music Pool clip once (no loop). Returns its length in seconds, 0 if nothing played.</summary>
        float PlayRandomPoolMusic();

        /// <summary>True while the next Music Pool track is still downloading (Addressables): a 0 from PlayRandomPoolMusic is worth retrying.</summary>
        bool IsPoolMusicLoading { get; }

        /// <summary>Fades the music source out and stops it. No-op when silent.</summary>
        void FadeOutMusic();

        /// <summary>Same, over a custom duration with a gentle (quadratic) curve. For long departure fades.</summary>
        void FadeOutMusic(float duration);

        // ── UI ───────────────────────────────────────────────────────────────
        void PlayUISound(UISoundType type);
        void PlayUISound(UISoundType type, float volume);
        /// <summary>One-shot at a pitch (also its speed), e.g. a small random jitter so repeated clicks don't tire the ear.</summary>
        void PlayUISound(UISoundType type, float volume, float pitch);
        void PlayUISoundLoop(UISoundType type, float volume = 1f);

        /// <summary>
        /// PlayUISoundLoop with a fade-in, for long background layers (loading screen drone) where an instant
        /// full-volume start clicks. Fades from the loop's CURRENT volume, so calling it on a playing loop or on an
        /// unfinished FadeOutUISoundLoop picks up from where it is.
        /// </summary>
        void FadeInUISoundLoop(UISoundType type, float volume, float fadeInDuration);

        void StopUISound(UISoundType type);
        void StopUISoundLoop(UISoundType type);

        /// <summary>
        /// Linearly fades this UI loop to 0 over <paramref name="duration"/>, then stops and clears it (same end state
        /// as StopUISoundLoop). No-op if there is no loop. UI counterpart of FadeOutSFXLoop.
        /// </summary>
        void FadeOutUISoundLoop(UISoundType type, float duration);
        void PlayUISoundProtected(UISoundType type);
        void PlayUISoundProtected(UISoundType type, float volume);
        void StopUISoundProtected(UISoundType type);

        // ── SFX ──────────────────────────────────────────────────────────────
        // Overloads without SFXBus use SFXBus.World.
        // Pools are independent per bus: the same SFXType looped on two buses gives TWO loops; stop/fade on the bus it plays on.
        AudioSource PlaySFX(SFXType type, Vector3 worldPosition, float volume = 1f);
        AudioSource PlaySFX(SFXType type, Vector3 worldPosition, float volume, SFXRolloff rolloff);
        AudioSource PlaySFX(SFXType type, SFXBus bus, Vector3 worldPosition, float volume = 1f);
        AudioSource PlaySFX(SFXType type, SFXBus bus, Vector3 worldPosition, float volume, SFXRolloff rolloff);

        AudioSource PlaySFXLoop(SFXType type, Vector3 worldPosition, float volume = 1f);
        AudioSource PlaySFXLoop(SFXType type, Vector3 worldPosition, float volume, SFXRolloff rolloff);
        AudioSource PlaySFXLoop(SFXType type, SFXBus bus, Vector3 worldPosition, float volume = 1f);
        AudioSource PlaySFXLoop(SFXType type, SFXBus bus, Vector3 worldPosition, float volume, SFXRolloff rolloff);

        void StopSFX(SFXType type);
        void StopSFX(SFXType type, SFXBus bus);
        void StopSFXLoop(SFXType type);
        void StopSFXLoop(SFXType type, SFXBus bus);

        /// <summary>
        /// Linearly fades this looping SFX's volume to 0 over <paramref name="duration"/>, then stops
        /// and clears it — same end state as StopSFXLoop, just not instant. Safe to call on a type with
        /// no active loop (no-op). Calling PlaySFXLoop or StopSFXLoop on the same type while a fade is
        /// in flight cancels the fade first, so they always win outright over a half-finished fade.
        /// </summary>
        void FadeOutSFXLoop(SFXType type, float duration);
        void FadeOutSFXLoop(SFXType type, SFXBus bus, float duration);

        AudioSource PlaySFXProtected(SFXType type, Vector3 worldPosition, float volume = 1f);
        AudioSource PlaySFXProtected(SFXType type, Vector3 worldPosition, float volume, SFXRolloff rolloff);
        AudioSource PlaySFXProtected(SFXType type, SFXBus bus, Vector3 worldPosition, float volume = 1f);
        AudioSource PlaySFXProtected(SFXType type, SFXBus bus, Vector3 worldPosition, float volume, SFXRolloff rolloff);
        void StopSFXProtected(SFXType type);
        void StopSFXProtected(SFXType type, SFXBus bus);

        // ── Mixer / Utility ──────────────────────────────────────────────────

        /// <summary>Maps 0..1 to dB. 0.75 = 0 dB (unaltered/unity gain). Above 0.75 boosts up to maxBoostDb; below attenuates to -80 dB floor.</summary>
        void SetMixerVolumeNormalized_from_0_to_1_ToDb(float volumeFrom0To1, MixerParameter parameter, float unityGainPoint = 0.75f, float maxBoostDb = 10f);

        /// <summary>It does not return an exact value; it is better to use GetMixerVolumeDB. Inverse of SetMixerVolumeNormalizedToDb. Reconstructs 0..1 from raw mixer dB using the same unityGainPoint/maxBoostDb curve.</summary>
        float GetMixerVolumeNormalized_from_0_to_1(MixerParameter parameter, float unityGainPoint = 0.75f, float maxBoostDb = 10f);

        /// <summary>
        /// The exact value.
        /// </summary>
        public float GetMixerVolumeDB(MixerParameter parameter);

        /// <summary>
        /// Where possible, try to use normalised equivalent methods. Warning! Do not set the value higher than +10 dB, to prevent the player from going deaf.
        /// </summary>
        public void SetMixerVolumeDB(MixerParameter parameter, float dB);

        /// <summary>
        /// Raw value of an exposed parameter, for non-volume quantities (filter cutoff, reverb wet level).
        /// After the first write, snapshots lose control of this parameter FOREVER (Unity: AudioMixer.SetFloat),
        /// so expose only parameters that snapshots do NOT animate.
        /// </summary>
        void SetMixerRawValue(MixerParameter parameter, float value);
        bool TryGetMixerRawValue(MixerParameter parameter, out float value);

        void StopIfPlaying(AudioSource source, AudioClip clip);
        void ClearSource(AudioSource source);

        /// <summary>
        /// 🔉 Ducks a mixer parameter to <paramref name="duckToNormalized"/> (0..1, same curve as
        /// SetMixerVolumeNormalized_from_0_to_1_ToDb) over <paramref name="fadeOutDuration"/>, then
        /// linearly restores the EXACT dB the parameter had the instant this was called — never a
        /// normalized re-derivation, so a player's own settings-menu value can't drift or round off.
        /// Restore starts automatically after fadeOutDuration; call RestoreMixerParameter early to
        /// trigger it sooner (e.g. on cancellation). Calling this again on the same parameter before
        /// the previous duck finished cancels that duck's restore and captures the CURRENT live dB
        /// (mid-fade or not) as the new restore target — ducks on one parameter never fight or stack.
        /// Pass a NEGATIVE fadeInDuration to hold the duck until RestoreMixerParameter is called
        /// explicitly — the auto-restore is skipped entirely.
        /// </summary>
        AudioDuckHandle DuckMixerParameter(MixerParameter parameter, float duckToNormalized, float fadeOutDuration, float fadeInDuration);

        /// <summary>
        /// Ends a duck early and restores its captured dB immediately, linearly over
        /// <paramref name="restoreDuration"/>. No-op if this handle was already restored or
        /// superseded by a newer duck on the same parameter (stale handle).
        /// </summary>
        void RestoreMixerParameter(AudioDuckHandle handle, float restoreDuration);

        /// <summary>
        /// 🚦 Single entry point for snapshot transitions in the whole project.
        /// Bypassing this (calling AudioMixerSnapshot.TransitionTo directly elsewhere)
        /// breaks the protection guarantee — never do that.
        /// </summary>
        void TransitionToSnapshot(AudioSnapshot snapshotEnum, float timeToReach);

        // 🌗 Multi-way blend (e.g. VoidDreadDirector's continuous Clean/Corrupted/Critical mix).
        // Same protection guarantee as the single-snapshot overload above.
        void TransitionToSnapshots(AudioSnapshot[] snapshotEnums, float[] weights, float timeToReach);
    }
}