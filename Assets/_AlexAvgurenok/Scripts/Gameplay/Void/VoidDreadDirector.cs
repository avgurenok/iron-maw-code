using Avgurenok.API;
using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Single source of truth for Void dread feedback — currently drives audio only, but
    /// exposes its tiered 0-1 values publicly so a future VoidDreadCameraFX can reuse the
    /// exact same remap without duplicating math. Lives on the LOCAL player's camera rig —
    /// only the owner's instance does anything meaningful (mirrors VoidExposureState).
    ///
    /// Ownership Gate:
    /// NetworkBehaviour specifically for this — Update() (and every audio channel it drives:
    /// drone, heartbeat, snapshot blend, phantom pulses) is disabled outright for non-owned
    /// instances in OnNetworkSpawn. Without this, every remote player's copy on this client
    /// would ALSO subscribe to the local player's own VoidExposureState/VoidHorizon (the only
    /// ones ever registered — see those classes' owner gates) and independently drive its own
    /// drone/heartbeat AudioSource and fire its own phantom-pulse SFX from the SAME local dread
    /// state — the drone/heartbeat/pulses would audibly stack once per spawned player instead
    /// of playing once. Mirrors VoidDreadCameraFX/AdrenalinCameraFX's gating pattern.
    ///
    /// Design intent:
    /// Void has no character, no stinger, no scream — dread here works through slow
    /// habituation and its violation (contrast), not intensity. Four independently-onsetting
    /// tiers, deliberately staggered so sound arrives LONG before light or camera react:
    ///
    ///  Subconscious (Awareness × multiplier → Awareness): sub-bass drone only, at the very
    ///  edge of perception. Nothing else changes. Player shouldn't consciously notice why
    ///  they're uneasy.
    ///
    ///  Corruption (Awareness → PullStart/_corruptionPeakRadiusDivisor): Master mixer bleeds
    ///  toward Corrupted snapshot — lowpass + faint distortion on EVERYTHING downstream of
    ///  Master, including voice chat. Phantom directional pulses start, rare at first. Ceiling
    ///  deliberately pushed a bit PAST PullStart, never as far as PullFull (near-lethal) — so
    ///  this layer keeps building a little further into the pull zone instead of instantly
    ///  maxing the moment the player crosses the boundary.
    ///
    ///  Critical (PullStart → PullFull): heartbeat layer fades in. Pulses accelerate.
    ///
    ///  VoidClose (PullFull → EventHorizon): Critical snapshot — world ambience gets cut
    ///  hard, near-silence except heartbeat/drone/pulses. The "held breath" climax.
    ///
    /// Every raw linear ramp above passes through _easeCurve before use — gentle non-linear
    /// shaping, not a hard exponential. Curve endpoints stay fixed at (0,0)→(1,1), so every
    /// "saturates exactly at this radius" guarantee elsewhere in this file (and in any consumer
    /// reading these properties) still holds — only the journey between the endpoints curves.
    /// </summary>
    public class VoidDreadDirector : NetworkBehaviour
    {
        [Header("Snapshots")]
        [Tooltip("How often (seconds) the snapshot blend target is recomputed. The transition " +
                 "time passed to AudioManager is slightly longer, so consecutive calls stay smooth.")]
        [SerializeField, Min(0.02f)] private float _snapshotUpdateInterval = 0.08f;

        [Header("Subconscious Onset")]
        [Tooltip("Sub-bass drone onset radius = VoidHorizon.AwarenessRadius × this. Deliberately " +
                 "far outside Awareness — this layer must arrive before anything else does.")]
        [SerializeField, Min(1f)] private float _subconsciousRangeMultiplier = 2.5f;

        [Header("Corruption Peak")]
        [Tooltip("CorruptionT reaches its 1.0 ceiling at PullStartRadius / this value, not exactly " +
                 "at PullStartRadius itself — a modest push further INTO the pull zone before " +
                 "topping out, so the layer keeps building past the boundary instead of instantly " +
                 "maxing the moment the player crosses it. Clamped so this can never reach as far " +
                 "as PullFullRadius (near-lethal territory) regardless of how high this is set.")]
        [SerializeField, Min(1f)] private float _corruptionPeakRadiusDivisor = 1.3f;

        [Header("Ease Shape")]
        [Tooltip("Applied to every raw linear 0→1 ramp below — gentle, NOT a sharp exponential. " +
                 "Endpoints stay fixed at (0,0)→(1,1); only the shape of the journey between them " +
                 "changes. Default is a soft symmetric ease — reshape freely for a more one-sided, " +
                 "purely-accelerating feel.")]
        [SerializeField] private AnimationCurve _easeCurve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);

        [Header("Sub-Bass Drone")]
        [SerializeField, RequiredValue] private AudioSource _droneSource;
        [SerializeField, Range(0f, 1f)] private float _droneMaxVolume = 0.18f;

        [Header("Heartbeat")]
        [SerializeField, RequiredValue] private AudioSource _heartbeatSource;
        [SerializeField, Range(0f, 1f)] private float _heartbeatMaxVolume = 0.5f;
        [SerializeField] private float _heartbeatMaxPitch = 1.35f;
        [Tooltip("Heartbeat volume at full monster threat (ThreatHeartbeat: owl, hunter). Louder than the void's own cap.")]
        [SerializeField, Range(0f, 1f)] private float _threatHeartbeatMaxVolume = 1f;

        [Tooltip("Fraction of max intensity already reached exactly at PullStartRadius — physically, " +
                 "reaching the pull zone IS already near the player's panic ceiling. Small headroom " +
                 "remains for the final push toward the event horizon.")]
        [SerializeField, Range(0.5f, 0.95f)] private float _heartbeatNearMaxFloor = 0.85f;

        [Header("Phantom Pulses")]
        [Tooltip("Virtual distance (meters) from the player the pulse is spatially placed at, " +
                 "along the direction toward the void — gives it a directional cue via normal " +
                 "3D panning without the void's TRUE distance affecting audibility.")]
        [SerializeField, Min(1f)] private float _pulseVirtualDistance = 8f;

        [Tooltip("Average seconds between pulses at the faintest active dread (just past Awareness).")]
        [SerializeField] private float _pulseIntervalAtOnset = 45f;

        [Tooltip("Average seconds between pulses at maximum dread (deep inside PullFull).")]
        [SerializeField] private float _pulseIntervalAtMaxDread = 4f;

        [Tooltip("Random jitter fraction applied to the computed interval — a Poisson-ish feel, " +
                 "never a metronome.")]
        [SerializeField, Range(0f, 0.9f)] private float _pulseJitter = 0.5f;

        [SerializeField, Range(0f, 1f)] private float _pulseVolume = 0.35f;

        // While the LOCAL player is boosted, dread snapshot blending is fully suspended and this
        // takes over instead — Adrenalin is a rare panic-button beat and must never get diluted by
        // a simultaneous Void-proximity blend. Ambient layers (drone/heartbeat/pulses) keep running
        // underneath — only the SNAPSHOT is overridden.
        [Header("Adrenalin Override")]
        [Tooltip("Linear fade duration into Adrenalin on boost start. Driven manually frame-by-frame " +
                 "(not AudioMixerSnapshot.TransitionTo's built-in easing, which reads as an abrupt " +
                 "jump on both ends regardless of duration) — this is a genuinely constant-rate blend.")]
        [SerializeField, Min(0.05f)] private float _adrenalinFadeInDuration = 0.6f;
        [Tooltip("Linear fade duration back to the current dread mix on boost end. Same manual-blend " +
                 "approach as fade-in.")]
        [SerializeField, Min(0.05f)] private float _adrenalinFadeOutDuration = 1.2f;

        public float SubBassT { get; private set; }
        public float CorruptionT { get; private set; }
        public float CriticalT { get; private set; }
        public float VoidCloseT { get; private set; }
        public float HeartbeatIntensityT { get; private set; }

        // Exposed so VoidDreadCameraFX can phase-lock the vignette pulse to the actual
        // playing clip (AudioSource.time already accounts for .pitch) instead of running
        // an independent sine generator that drifts against what the player hears.
        public AudioSource HeartbeatSource => _heartbeatSource;

        private VoidHorizon _voidHorizon;
        private VoidExposureState _localExposure;
        private AdrenalinBoostState _localAdrenalin;
        private IDisposable _horizonSubscription;
        private IDisposable _exposureSubscription;
        private IDisposable _adrenalinSubscription;

        private readonly Lazy<IAudioWriteService> _audioWrite =
            new(() => ServiceLocator.Resolve<IAudioWriteService>());

        private float _snapshotTimer;
        private float _pulseTimer;

        private static readonly SFXType[] PulseVariants =
        {
            SFXType.VoidPhantomPulse0,
            SFXType.VoidPhantomPulse1,
            SFXType.VoidPhantomPulse2,
            SFXType.VoidPhantomPulse3,
        };

        private static readonly AudioSnapshot[] SnapshotBlendKeys =
        {
            AudioSnapshot.Clean,
            AudioSnapshot.Corrupted,
            AudioSnapshot.Critical,
        };

        private readonly float[] _snapshotBlendWeights = new float[3];

        // Separate 4-way key set for the Adrenalin fade — reuses the same dread mix indices
        // (0-2) plus Adrenalin at index 3, so fading can blend "whatever the dread mix currently
        // is" against Adrenalin without needing to know which of Clean/Corrupted/Critical it is.
        private static readonly AudioSnapshot[] AdrenalinFadeKeys =
        {
            AudioSnapshot.Clean,
            AudioSnapshot.Corrupted,
            AudioSnapshot.Critical,
            AudioSnapshot.Adrenalin,
        };

        private readonly float[] _adrenalinFadeWeights = new float[4];
        private CancellationTokenSource _adrenalinFadeCts;

        public override void OnNetworkSpawn()
        {
            if (!IsOwner || !IsLocalPlayer)
            {
                enabled = false; // Update() never runs at all for remote instances on this client
                return;
            }

            var registry = ServiceLocator.Resolve<IRuntimeRegistry>();

            _horizonSubscription = registry.Slot<VoidHorizon>().Bind(horizon => { _voidHorizon = horizon; return () => _voidHorizon = null; });

            _exposureSubscription = registry.Slot<VoidExposureState>().Bind(exposure => { _localExposure = exposure; return () => _localExposure = null; });

            // AdrenalinBoostState only registers itself here while IsOwner (see that
            // class) — mirrors VoidHorizon/VoidExposureState, so this always resolves to
            // the LOCAL player's own boost, never a teammate's.
            _adrenalinSubscription = registry.Subscribe<AdrenalinBoostState>(
                onAdd: boost =>
                {
                    _localAdrenalin = boost;
                    boost.OnBoostedStateChanged += OnLocalAdrenalinBoostChanged;
                },
                onRemove: boost =>
                {
                    boost.OnBoostedStateChanged -= OnLocalAdrenalinBoostChanged;
                    if (_localAdrenalin == boost) _localAdrenalin = null;
                });

            EnsurePlaying(_droneSource);
            EnsurePlaying(_heartbeatSource);
            ScheduleNextPulse(farInterval: true);
        }

        public override void OnDestroy()
        {
            base.OnDestroy();
            _horizonSubscription?.Dispose();
            _exposureSubscription?.Dispose();
            _adrenalinSubscription?.Dispose();
            _adrenalinFadeCts?.Cancel();
            _adrenalinFadeCts?.Dispose();
            _adrenalinFadeCts = null;
            ResetToClean();
        }

        private void Update()
        {
            // A ghost feels no dread: no drone, heart, phantom pulses or corrupted mix, whatever is near. Tiers read 0,
            // so VoidDreadCameraFX (dither, glitch) and the snapshot blend land on clean too.
            if (PlayerGhost.LocalIsGhost)
            {
                SubBassT = CorruptionT = CriticalT = VoidCloseT = HeartbeatIntensityT = 0f;
                FadeOutAmbientLayers();
                if (_localExposure != null) TickSnapshotBlend();
                return;
            }

            if (_voidHorizon == null || _localExposure == null)
            {
                FadeOutAmbientLayers();
                ApplyOwlHeartbeat();
                return;
            }

            ComputeTiers();
            UpdateAmbientLayers();
            ApplyOwlHeartbeat();
            TickSnapshotBlend();
            TickPhantomPulse();
        }

        private void ComputeTiers()
        {
            // Perceived, not real: the intro climb must not trigger dread. Gameplay still uses the real distance elsewhere.
            float distance = _voidHorizon.Perceive(_localExposure.DistanceToVoid);
            float awareness = _voidHorizon.AwarenessRadius;
            float pullStart = _voidHorizon.PullStartRadius;
            float pullFull = _voidHorizon.PullFullRadius;
            float subconscious = awareness * _subconsciousRangeMultiplier;

            // Never lets the ceiling reach as far as pullFull, regardless of inspector tuning —
            // that radius is near-lethal territory, not a meaningful "peak dread" marker.
            float corruptionPeakRadius = Mathf.Max(pullStart / _corruptionPeakRadiusDivisor, pullFull);

            SubBassT = distance <= pullStart
                ? 1f
                : Ease(Mathf.InverseLerp(subconscious, pullStart, distance));

            CorruptionT = distance <= corruptionPeakRadius
                ? 1f
                : Ease(Mathf.InverseLerp(awareness, corruptionPeakRadius, distance));

            CriticalT = Ease(Mathf.InverseLerp(pullStart, pullFull, distance));
            VoidCloseT = Ease(Mathf.InverseLerp(pullFull, _voidHorizon.EventHorizonRadius, distance));

            HeartbeatIntensityT = distance <= pullStart
                ? Mathf.Lerp(_heartbeatNearMaxFloor, 1f, Ease(Mathf.InverseLerp(pullStart, _voidHorizon.EventHorizonRadius, distance)))
                : Ease(Mathf.InverseLerp(awareness, pullStart, distance));
        }

        private float Ease(float linearT) => _easeCurve.Evaluate(Mathf.Clamp01(linearT));

        private void UpdateAmbientLayers()
        {
            _droneSource.volume = SubBassT * _droneMaxVolume;
            _heartbeatSource.volume = HeartbeatIntensityT * _heartbeatMaxVolume;
            _heartbeatSource.pitch = Mathf.Lerp(1f, _heartbeatMaxPitch, HeartbeatIntensityT);
        }

        /// <summary>
        /// A monster threat (owl dive, hunter closing in) races the same heart (one heartbeat, never two): MAX with the void tier,
        /// so the vignette pulse in VoidDreadCameraFX follows it too. No void source: the owl alone drives it.
        /// </summary>
        private void ApplyOwlHeartbeat()
        {
            float owl = ThreatHeartbeat.Intensity;
            bool hasVoid = _voidHorizon != null && _localExposure != null;
            if (!hasVoid) HeartbeatIntensityT = 0f;
            if (owl <= HeartbeatIntensityT) return;
            HeartbeatIntensityT = owl;
            _heartbeatSource.volume = Mathf.Max(_heartbeatSource.volume, owl * _threatHeartbeatMaxVolume);
            _heartbeatSource.pitch = Mathf.Lerp(1f, _heartbeatMaxPitch, owl);
        }

        private void FadeOutAmbientLayers()
        {
            _droneSource.volume = Mathf.MoveTowards(_droneSource.volume, 0f, Time.deltaTime * 0.2f);
            _heartbeatSource.volume = Mathf.MoveTowards(_heartbeatSource.volume, 0f, Time.deltaTime * 0.2f);
        }

        private static void EnsurePlaying(AudioSource source)
        {
            source.volume = 0f;
            if (!source.isPlaying) source.Play();
        }

        /// <summary>
        /// Three-way blend, not a single Lerp: Critical takes over from Corrupted specifically
        /// via VoidCloseT, so the near-silence climax is its own state, not just "more of the
        /// same corruption". CorruptionT alone already saturates to 1 past its peak radius
        /// (Mathf.InverseLerp clamps), so it doubles as the base weight for both.
        /// </summary>
        private void TickSnapshotBlend()
        {
            // Adrenalin always wins outright — stop touching the mixer entirely while
            // boosted, so no per-frame Void blend can fight or overwrite the Adrenalin
            // snapshot transition. Edge transitions (enter/exit boost) are handled by
            // OnLocalAdrenalinBoostChanged, not here.
            if (_localAdrenalin != null && _localAdrenalin.IsBoosted) return;

            _snapshotTimer -= Time.deltaTime;
            if (_snapshotTimer > 0f) return;
            _snapshotTimer = _snapshotUpdateInterval;

            _snapshotBlendWeights[0] = 1f - CorruptionT; // Clean
            _snapshotBlendWeights[1] = CorruptionT * (1f - VoidCloseT); // Corrupted
            _snapshotBlendWeights[2] = CorruptionT * VoidCloseT; // Critical

            _audioWrite.Value.TransitionToSnapshots(SnapshotBlendKeys, _snapshotBlendWeights, _snapshotUpdateInterval * 1.5f);
        }

        /// <summary>
        /// Edge-triggered, not polled — fires exactly once per boost start/end. TickSnapshotBlend
        /// gates itself off for the whole boosted duration (see above), so this owns the mixer
        /// exclusively while fading — no per-frame Void blend can fight it mid-fade.
        /// </summary>
        private void OnLocalAdrenalinBoostChanged(bool isBoosted)
        {
            _adrenalinFadeCts?.Cancel();
            _adrenalinFadeCts?.Dispose();
            _adrenalinFadeCts = new CancellationTokenSource();

            if (isBoosted) FadeToAdrenalinAsync(_adrenalinFadeCts.Token).Forget();
            else FadeFromAdrenalinAsync(_adrenalinFadeCts.Token).Forget();
        }

        /// <summary>
        /// Manual constant-rate blend — NOT AudioMixerSnapshot.TransitionTo, whose built-in easing
        /// reads as an abrupt jump on both ends regardless of duration. Starts from whatever the
        /// dread mix currently is (captured once, held fixed for the whole fade — Adrenalin owns
        /// the mixer now, dread shouldn't keep moving underneath it) and blends toward pure Adrenalin.
        /// </summary>
        private async UniTaskVoid FadeToAdrenalinAsync(CancellationToken token)
        {
            float startClean = _snapshotBlendWeights[0];
            float startCorrupted = _snapshotBlendWeights[1];
            float startCritical = _snapshotBlendWeights[2];

            float elapsed = 0f;
            while (elapsed < _adrenalinFadeInDuration)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / _adrenalinFadeInDuration);

                _adrenalinFadeWeights[0] = Mathf.Lerp(startClean, 0f, t);
                _adrenalinFadeWeights[1] = Mathf.Lerp(startCorrupted, 0f, t);
                _adrenalinFadeWeights[2] = Mathf.Lerp(startCritical, 0f, t);
                _adrenalinFadeWeights[3] = t;

                _audioWrite.Value.TransitionToSnapshots(AdrenalinFadeKeys, _adrenalinFadeWeights, Time.deltaTime);

                bool cancelled = await UniTask.Yield(PlayerLoopTiming.Update, token).SuppressCancellationThrow();
                if (cancelled) return;
            }
        }

        /// <summary>
        /// Mirrors FadeToAdrenalinAsync but blends toward the LIVE dread mix every frame (via
        /// ComputeTiers/CorruptionT/VoidCloseT, already running every Update) rather than a fixed
        /// target — the player may have moved closer to or further from the Void during the whole
        /// boost, so the fade-out must land wherever dread actually is NOW, not where it was at
        /// boost-start. Once t reaches 1, TickSnapshotBlend reopens (_snapshotTimer reset) and takes
        /// back over seamlessly, since the fade already landed exactly on the same live values.
        /// </summary>
        private async UniTaskVoid FadeFromAdrenalinAsync(CancellationToken token)
        {
            float elapsed = 0f;
            while (elapsed < _adrenalinFadeOutDuration)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / _adrenalinFadeOutDuration);

                float targetClean = 1f - CorruptionT;
                float targetCorrupted = CorruptionT * (1f - VoidCloseT);
                float targetCritical = CorruptionT * VoidCloseT;

                _adrenalinFadeWeights[0] = Mathf.Lerp(0f, targetClean, t);
                _adrenalinFadeWeights[1] = Mathf.Lerp(0f, targetCorrupted, t);
                _adrenalinFadeWeights[2] = Mathf.Lerp(0f, targetCritical, t);
                _adrenalinFadeWeights[3] = 1f - t;

                _audioWrite.Value.TransitionToSnapshots(AdrenalinFadeKeys, _adrenalinFadeWeights, Time.deltaTime);

                bool cancelled = await UniTask.Yield(PlayerLoopTiming.Update, token).SuppressCancellationThrow();
                if (cancelled) return;
            }

            _snapshotTimer = 0f; // hand back to TickSnapshotBlend immediately, no stale gap
        }

        private void TickPhantomPulse()
        {
            if (CorruptionT <= 0f) return; // nothing calls before Awareness — only the drone exists that far out

            _pulseTimer -= Time.deltaTime;
            if (_pulseTimer > 0f) return;

            PlayPhantomPulse();
            ScheduleNextPulse(farInterval: false);
        }

        private void PlayPhantomPulse()
        {
            Vector3 toVoid = (_voidHorizon.WorldPosition - transform.position).normalized;
            Vector3 pulsePosition = transform.position + toVoid * _pulseVirtualDistance;

            float intensity = Mathf.Max(CorruptionT, CriticalT, VoidCloseT);
            SFXType variant = PulseVariants[UnityEngine.Random.Range(0, PulseVariants.Length)];
            _audioWrite.Value.PlaySFX(variant, pulsePosition, _pulseVolume * intensity);
        }

        private void ScheduleNextPulse(bool farInterval)
        {
            float intensity = farInterval ? 0f : Mathf.Max(CorruptionT, CriticalT, VoidCloseT);
            float baseInterval = Mathf.Lerp(_pulseIntervalAtOnset, _pulseIntervalAtMaxDread, intensity);
            float jitter = baseInterval * _pulseJitter * UnityEngine.Random.Range(-1f, 1f);
            _pulseTimer = Mathf.Max(0.5f, baseInterval + jitter);
        }

        private void OnDisable()
        {
            // Temporarily disabled (not destroyed) must not leave the mixer corrupted either.
            _adrenalinFadeCts?.Cancel();
            _adrenalinFadeCts?.Dispose();
            _adrenalinFadeCts = null;
            ResetToClean();
        }

        private void ResetToClean()
        {
            if (!_audioWrite.IsValueCreated) return; // Service never resolved, nothing to reset.
            _audioWrite.Value.TransitionToSnapshot(AudioSnapshot.Clean, 3f);
        }
    }
}
