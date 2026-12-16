using System;
using System.Collections.Generic;
using System.Threading;
using Avgurenok.API;
using Cysharp.Threading.Tasks;
using DG.Tweening;
using UnityEngine;
using UnityEngine.Audio;

namespace Avgurenok.Core
{
    /// <summary>
    /// Reusable AudioSource pool keyed by any sound-type enum. The same class serves UI (2D) and SFX (3D),
    /// regular and protected pools; only the constructor parameters differ.
    /// </summary>
    internal sealed class SourcePool<TSoundType> where TSoundType : Enum
    {
        // Sources are NOT parented to the train car: the pool lives on the persistent AudioManager while cars
        // despawn, so parented slots would die with them. Instead a slot remembers a local position inside
        // its frame and is re-projected once per frame.
        private sealed class FollowEntry
        {
            public AudioSource Source;
            public Transform Frame;              // null = slot follows nothing
            public Vector3 LocalPosition;
            public Vector3 LastAppliedWorld;     // mismatch = someone wrote the position externally
        }

        #region STATE

        private readonly List<AudioSource> _sources = new();
        private readonly Dictionary<AudioSource, TSoundType> _activeType = new();
        private readonly Dictionary<TSoundType, AudioSource> _loopingSources = new();

        // At most one fade per source in either direction: every loop entry point kills the existing one first,
        // so fades never stack and a fade-in over an unfinished fade-out always wins cleanly.
        private readonly Dictionary<AudioSource, Tween> _activeFades = new();

        // Entries are created once per source and reused, so there is no steady garbage.
        private readonly Dictionary<AudioSource, FollowEntry> _followBySource = new();
        private readonly List<FollowEntry> _followEntries = new();

        private readonly Transform _parent;
        private readonly string _label;
        private readonly AudioMixerGroup _mixerGroup;
        private readonly float _spatialBlend;
        private readonly bool _growWhenExhausted;                  // true = protected pool, never steals
        private readonly Func<Vector3, Transform> _resolveMotionFrame; // null = pool follows nothing

        #endregion

        #region CONSTRUCTION

        public SourcePool(Transform parent, string label, int size, AudioMixerGroup mixerGroup,
            float spatialBlend, bool growWhenExhausted = false, Func<Vector3, Transform> resolveMotionFrame = null)
        {
            _parent = parent;
            _label = label;
            _mixerGroup = mixerGroup;
            _spatialBlend = spatialBlend;
            _growWhenExhausted = growWhenExhausted;
            _resolveMotionFrame = resolveMotionFrame;

            for (int i = 0; i < size; i++)
                _sources.Add(CreateSource($"{label}_Source_{i}"));
        }

        #endregion

        // One-shots: a slot is rented, plays and releases itself. Nothing is guaranteed beyond the clip length;
        // use the protected pool for sounds that must finish.
        #region ONE-SHOTS

        /// <summary>Overload without rolloff, for the 2D UI pool.</summary>
        public AudioSource Play(TSoundType type, AudioClip clip, Vector3 worldPosition, float volume, CancellationToken token) =>
            Play(type, clip, worldPosition, volume, SFXRolloff.Default, token);

        public AudioSource Play(TSoundType type, AudioClip clip, Vector3 worldPosition, float volume, SFXRolloff rolloff, CancellationToken token)
        {
            AudioSource source = Rent();
            if (source == null) return null;

            source.transform.position = worldPosition;
            source.clip = clip;
            source.volume = Mathf.Clamp01(volume);

            ApplyRolloff(source, rolloff);
            TryBeginMotionFollow(source, worldPosition);

            source.Play();
            _activeType[source] = type;

            // Pitch changes real duration: 0.86 plays ~16% longer than the clip. A clip the web player is still
            // decoding has no length yet (reading it logs two engine lines per sound): wait for playback to end instead.
            float playbackSeconds = clip.loadState == AudioDataLoadState.Loaded
                ? clip.length / Mathf.Max(0.01f, Mathf.Abs(source.pitch))
                : -1f;
            ReleaseAfterPlaybackAsync(source, playbackSeconds, token).Forget();

            return source;
        }

        /// <summary>Stops every currently playing one-shot of this type (e.g. spammed clicks).</summary>
        public void StopAllOfType(TSoundType type)
        {
            for (int i = 0; i < _sources.Count; i++)
            {
                AudioSource source = _sources[i];

                if (source == null) continue;
                if (!source.isPlaying) continue;
                if (!_activeType.TryGetValue(source, out TSoundType activeType)) continue;
                if (!activeType.Equals(type)) continue;

                source.Stop();
                source.clip = null;
                _activeType.Remove(source);
            }
        }

        #endregion

        // Loops: each type has a dedicated source outside the rental pool, so a loop can't be stolen by a
        // one-shot and a repeated Play never stacks a second copy.
        #region LOOPS

        public AudioSource PlayLoop(TSoundType type, AudioClip clip, Vector3 worldPosition, float volume) =>
            PlayLoop(type, clip, worldPosition, volume, SFXRolloff.Default);

        public AudioSource PlayLoop(TSoundType type, AudioClip clip, Vector3 worldPosition, float volume, SFXRolloff rolloff) =>
            StartLoop(type, clip, worldPosition, volume, rolloff, fadeInDuration: 0f);

        /// <summary>
        /// Like PlayLoop, but volume reaches the target over <paramref name="duration"/>, starting from the slot's
        /// CURRENT volume, so re-calling on a playing loop neither drops it to silence nor restarts the ramp.
        /// </summary>
        public AudioSource FadeInLoop(TSoundType type, AudioClip clip, Vector3 worldPosition, float volume, float duration) =>
            FadeInLoop(type, clip, worldPosition, volume, duration, SFXRolloff.Default);

        public AudioSource FadeInLoop(TSoundType type, AudioClip clip, Vector3 worldPosition, float volume, float duration, SFXRolloff rolloff) =>
            StartLoop(type, clip, worldPosition, volume, rolloff, Mathf.Max(0f, duration));

        private AudioSource StartLoop(TSoundType type, AudioClip clip, Vector3 worldPosition,
            float volume, SFXRolloff rolloff, float fadeInDuration)
        {
            if (!_loopingSources.TryGetValue(type, out AudioSource source) || source == null)
            {
                source = CreateSource($"{_label}_Loop_{type}");
                source.loop = true;
                _loopingSources[type] = source;
            }

            KillActiveFade(source);

            float targetVolume = Mathf.Clamp01(volume);
            bool fading = fadeInDuration > 0f;

            source.transform.position = worldPosition;

            // Read isPlaying BEFORE the possible Stop() below: a silent slot must fade from zero or the first frame clicks.
            if (!fading) source.volume = targetVolume;
            else if (!source.isPlaying) source.volume = 0f;

            ApplyRolloff(source, rolloff);
            TryBeginMotionFollow(source, worldPosition);

            if (source.clip != clip)
            {
                source.Stop();
                source.clip = clip;
            }

            if (!source.isPlaying)
                source.Play();

            if (fading) BeginFade(source, targetVolume, fadeInDuration, stopOnComplete: false);

            return source;
        }

        /// <summary>Instantly stops this type's dedicated loop. No-op if there is none.</summary>
        public void StopLoop(TSoundType type)
        {
            if (!_loopingSources.TryGetValue(type, out AudioSource source) || source == null) return;

            KillActiveFade(source);
            source.Stop();
            source.clip = null;
        }

        /// <summary>Linearly fades the loop to zero, then stops and clears it (same end state as StopLoop).</summary>
        public void FadeOutLoop(TSoundType type, float duration)
        {
            if (!_loopingSources.TryGetValue(type, out AudioSource source) || source == null) return;
            if (!source.isPlaying) return;

            KillActiveFade(source);
            BeginFade(source, 0f, duration, stopOnComplete: true);
        }

        // SetUpdate(true): volume must ignore timeScale (loading screen and pause run at timeScale = 0).
        // SetLink: the tween dies with the source instead of touching a destroyed object in OnComplete.
        private void BeginFade(AudioSource source, float targetVolume, float duration, bool stopOnComplete)
        {
            Tween fade = source
                .DOFade(targetVolume, Mathf.Max(0f, duration))
                .SetEase(Ease.Linear)
                .SetUpdate(true)
                .SetLink(source.gameObject)
                .OnComplete(() =>
                {
                    if (stopOnComplete)
                    {
                        source.Stop();
                        source.clip = null;
                    }

                    _activeFades.Remove(source);
                });

            _activeFades[source] = fade;
        }

        #endregion

        // Motion follow: a sound started inside a moving car rides with it. Otherwise at train speed a 0.4 s clip
        // lags several meters behind and drifts into one ear. Callers know nothing about this.
        #region MOTION FOLLOW

        /// <summary>
        /// One pass per frame, called by AudioManager in LastPostLateUpdate. Self-cleaning: finished, stolen or
        /// destroyed sources drop out on their own, so Stop methods don't need to clear the binding.
        /// </summary>
        public void TickMotionFollow()
        {
            for (int i = 0; i < _followEntries.Count; i++)
            {
                FollowEntry entry = _followEntries[i];
                if (entry.Frame == null) continue;

                AudioSource source = entry.Source;
                if (source == null || !source.isPlaying)
                {
                    entry.Frame = null;
                    continue;
                }

                // An external absolute position write always wins and becomes the new anchor.
                Vector3 current = source.transform.position;
                if (current != entry.LastAppliedWorld)
                    entry.LocalPosition = entry.Frame.InverseTransformPoint(current);

                Vector3 next = entry.Frame.TransformPoint(entry.LocalPosition);
                source.transform.position = next;
                entry.LastAppliedWorld = next;
            }
        }

        // Must be called AFTER ApplyRolloff: it needs the slot's final spatialBlend.
        private void TryBeginMotionFollow(AudioSource source, Vector3 worldPosition)
        {
            FollowEntry entry = GetOrCreateFollowEntry(source);
            entry.Frame = null; // clear the binding left by the slot's previous occupant

            if (_resolveMotionFrame == null) return;
            if (source.spatialBlend <= 0.001f) return; // 2D has no panning, nothing to follow

            Transform frame = _resolveMotionFrame(worldPosition);
            if (frame == null) return;

            entry.Frame = frame;
            entry.LocalPosition = frame.InverseTransformPoint(worldPosition);
            entry.LastAppliedWorld = worldPosition;
        }

        private FollowEntry GetOrCreateFollowEntry(AudioSource source)
        {
            if (_followBySource.TryGetValue(source, out FollowEntry existing)) return existing;

            var created = new FollowEntry { Source = source };
            _followBySource[source] = created;
            _followEntries.Add(created);

            return created;
        }

        #endregion

        // Internals: slots are shared, so every piece of state on them must be set explicitly,
        // or it silently leaks into the next unrelated sound.
        #region INTERNALS

        private AudioSource Rent()
        {
            for (int i = 0; i < _sources.Count; i++)
            {
                AudioSource source = _sources[i];
                if (source == null) continue;
                if (!source.isPlaying) return source;
            }

            // Protected pool grows instead of stealing, so nothing is cut off.
            if (_growWhenExhausted)
            {
                AudioSource grown = CreateSource($"{_label}_Source_{_sources.Count}");
                _sources.Add(grown);
                return grown;
            }

            // Regular pool steals the oldest slot and moves it to the back of the queue.
            AudioSource stolen = _sources[0];
            if (stolen == null) return null;

            _sources.RemoveAt(0);
            _sources.Add(stolen);
            _activeType.Remove(stolen);

            return stolen;
        }

        private AudioSource CreateSource(string name)
        {
            var sourceObject = new GameObject(name);
            sourceObject.transform.SetParent(_parent);

            AudioSource source = sourceObject.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = _spatialBlend;
            source.outputAudioMixerGroup = _mixerGroup;
            source.dopplerLevel = 0f; // see SFXRolloff.DopplerLevel: train jitter breaks pitch

            return source;
        }

        /// <summary>
        /// Slots are reused by many sounds, so min/max/rolloff/blend/pitch/doppler are set explicitly on every call.
        /// The low-pass filter is added lazily and disabled when the current call doesn't request occlusion.
        /// </summary>
        private void ApplyRolloff(AudioSource source, SFXRolloff rolloff)
        {
            source.rolloffMode = rolloff.Mode;
            source.minDistance = rolloff.MinDistance;
            source.maxDistance = rolloff.MaxDistance;
            source.spatialBlend = rolloff.SpatialBlend ?? _spatialBlend;
            source.pitch = rolloff.Pitch ?? 1f;
            source.dopplerLevel = rolloff.DopplerLevel ?? 0f;

            // Leg condition weather (whiteout): 3D world sounds carry less far. Its low-pass is on the world bus
            // (TrainWarmthAudio), only while the listener is off the train.
            bool world3D = source.spatialBlend > 0.5f;
            if (world3D && AcousticWeather.RangeCut > 0f)
                source.maxDistance = Mathf.Max(source.minDistance + 0.1f, AcousticWeather.Reach(rolloff.MaxDistance));
            ApplyLowPass(source, rolloff.LowPassCutoffHz);

            // Web: this call's bus and low-pass travel to the browser graph as a tag in spatialBlend, before Play,
            // so the first frame already goes through the right filter. No-op outside web.
            WebAudioSourceTag.Apply(source);
        }

        private void ApplyLowPass(AudioSource source, float? cutoffHz)
        {
            AudioLowPassFilter filter = source.GetComponent<AudioLowPassFilter>();

            if (!cutoffHz.HasValue)
            {
                // No AddComponent: most slots never need the filter; only disable one added earlier.
                if (filter != null) filter.enabled = false;
                return;
            }

            if (filter == null) filter = source.gameObject.AddComponent<AudioLowPassFilter>();

            filter.enabled = true;
            filter.cutoffFrequency = cutoffHz.Value;
        }

        // A fade left over from a previous call must die before the slot is repurposed or hard-stopped.
        private void KillActiveFade(AudioSource source)
        {
            if (!_activeFades.TryGetValue(source, out Tween fade)) return;

            if (fade.IsActive()) fade.Kill();
            _activeFades.Remove(source);
        }

        private async UniTaskVoid ReleaseAfterPlaybackAsync(AudioSource source, float clipLength, CancellationToken token)
        {
            if (clipLength >= 0f)
            {
                await UniTask.Delay(TimeSpan.FromSeconds(clipLength), cancellationToken: token).SuppressCancellationThrow();
            }
            else
            {
                // Unknown length: poll until this sound stops (or the slot is reused).
                AudioClip clip = source.clip;
                await UniTask.Yield(PlayerLoopTiming.Update, token).SuppressCancellationThrow();
                await UniTask.WaitWhile(() => source != null && source.clip == clip && source.isPlaying,
                    cancellationToken: token).SuppressCancellationThrow();
            }
            if (source == null) return;

            // Don't touch a slot that Rent() has already handed to a newer sound.
            if (source.clip == null || source.isPlaying) return;
            source.clip = null;
        }

        #endregion
    }
}
