using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Single owner of every void-dread VISUAL reaction — camera shake/lean/FOV, a vignette request
    /// to GlobalVolumeCompositor (MAX-combined, so it can only deepen other claimants' vignette), and the VHS/program-
    /// corruption passes (IDitherFxService/IGlitchFxService). Sibling of VoidDreadDirector on
    /// the LOCAL player's camera rig — reads its public tiers instead of recomputing them.
    ///
    /// Three signal families, each with a different growth shape:
    /// EARLY-CAPPED (Dither, Glitch): driven purely by CorruptionT. CustomPasses have a hard
    /// downstream ceiling (MinColorLevels, auto-flicker peak) — once CorruptionT saturates at
    /// VoidDreadDirector's CorruptionPeakRadius, these are already at their configured maximum
    /// and CANNOT meaningfully escalate further through Critical/VoidClose. That's deliberate,
    /// not a missing feature — pushing more into an already-maxed 0..1 signal is a no-op.
    ///
    /// Glitch specifically: VoidDreadCameraFX only ever writes SetBaseIntensity(_glitchCurve
    /// .Evaluate(CorruptionT)) here, plus ONE one-shot TriggerSpike on surrender. The felt
    /// spike FREQUENCY/PEAK you see on screen is entirely GlitchScreenPass's own auto-flicker
    /// (_autoFlickerFloor/Peak, _min/maxTimeBetweenAutoFlickers), which already reads that same
    /// base intensity internally — a second, independent spike-cadence loop used to live here
    /// too (TickGlitchSpikeCadence) and its Max()-composition with the base signal silently
    /// swallowed _glitchCurve's shape, making the curve look like a no-op. Removed — do not
    /// re-add a cadence timer here; tune GlitchScreenPass's own fields instead.
    ///
    /// TWO-STAGE (Vignette): CorruptionT for the early ramp, then CombinedLateT()
    /// for a SECOND ramp spanning the whole PullStart→EventHorizon stretch — this is what
    /// keeps it visibly climbing through Critical instead of going flat once CorruptionT
    /// alone saturates. (FilmGrain used to share this stage — removed: noise at 360p is
    /// mush, and dropping it lets the build strip URP's film grain textures/variants.)
    ///
    /// PHYSICAL, blended (Shake, Lean, FOV pull-in): Max(PullIntensity, CorruptionT × a small
    /// weight) — a faint pre-tremor starting at Awareness, fully replaced by the real physical
    /// pull once PullIntensity itself wakes up at PullStart.
    ///
    /// HEARTBEAT VIGNETTE PULSE: phase-locked to VoidDreadDirector's heartbeat AudioSource via
    /// AudioSource.time, not an independent BPM generator — the clip's own measured period IS
    /// the pulse period, at any pitch. See HeartbeatClip* constants; do not reintroduce inspector
    /// BPM fields here, the clip is final and any drift is a bug, not a tuning target.
    ///
    /// Ownership boundary with PlayerCameraController:
    /// Never writes to Camera/_cameraRoot transform directly — PlayerCameraController stays the
    /// sole writer of the final camera transform. This exposes ShakeOffset / LeanRollDegrees /
    /// FOVPullInDegrees as plain numbers for it to fold into its own composition.
    ///
    /// Execution order:
    /// Computes everything in Update() — Unity finishes ALL Update() calls before ANY
    /// LateUpdate() call, so PlayerCameraController.LateUpdate() always sees this frame's fresh
    /// values regardless of its own [DefaultExecutionOrder(-2000)]. The +100 order here only
    /// guarantees this runs AFTER VoidDreadDirector's Update() (default order 0) within the same
    /// Update phase — otherwise CorruptionT etc. would read one frame stale. 🕳️🎥
    ///
    /// Ownership Gate:
    /// NetworkBehaviour specifically for this — Update() does nothing at all for
    /// non-owned instances (remote players' rigs on this client), not just the Volume.
    /// Shake/lean/FOV/Volume/dither/glitch would otherwise tick uselessly per remote
    /// player per client. Mirrors PlayerCameraController.ActivateLocalCamera() gating.
    /// ForceDreadFxOff() is the idempotent choke point back to off, called from OnNetworkDespawn.
    /// </summary>
    [DefaultExecutionOrder(100)]
    public class VoidDreadCameraFX : NetworkBehaviour, IRuntimable, ICameraEffectSource, IGlobalVolumeEffectSource
    {
        [Header("Compositor")]
        [Tooltip("Same rig's compositor — this source registers itself here instead of PlayerCameraController reaching for VoidDreadCameraFX directly.")]
        [SerializeField, RequiredValue] private CameraEffectsCompositor _compositor;

        /// <summary>ICameraEffectSource — PlayerCameraController's FOV pull-in is a narrowing, so this reports negative.</summary>
        float ICameraEffectSource.FOVDeltaDegrees => -FOVPullInDegrees;
        Vector3 ICameraEffectSource.ShakeOffset => ShakeOffset;
        float ICameraEffectSource.LeanRollDegrees => LeanRollDegrees;

        [Tooltip("Same rig. Sole writer of GlobalGameVolume; the dread vignette is requested through it.")]
        [SerializeField, RequiredValue] private GlobalVolumeCompositor _globalVolumeCompositor;

        // IGlobalVolumeEffectSource: only the vignette channel.
        public float ExposureEvDelta => 0f;
        public float LensDistortionDelta => 0f;
        public float TemperatureDelta => 0f;
        public float TintDelta => 0f;
        public float SaturationDelta => 0f;
        public float ContrastDelta => 0f;
        public float FogAttenuationMultiplier => 1f;
        public float VignetteIntensity { get; private set; }
        public Color VignetteColor { get; private set; } = Color.black;

        [Header("Sources")]
        [Tooltip("Same rig as VoidDreadDirector — no spawn-race to solve, so a direct reference, " +
                 "not a registry subscribe.")]
        [SerializeField, RequiredValue] private VoidDreadDirector _dreadDirector;

        [Header("Early Onset — small physical pre-tremor before the pull itself begins")]
        [Tooltip("Shake/lean/FOV take Max(PullIntensity, CorruptionT × this) — a SMALL early " +
                 "contribution starting at Awareness, so something already feels wrong before " +
                 "PullIntensity wakes up at PullStart. Once real pull starts, PullIntensity " +
                 "dominates on its own — this term only matters in the Corruption stretch.")]
        [SerializeField, Range(0f, 0.5f)] private float _earlyPhysicalWeight = 0.2f;

        [Header("Shake — chaotic tremor")]
        [SerializeField] private float _shakeAmplitude = 0.05f;
        [SerializeField] private float _shakeFrequency = 18f;

        [Header("Lean — directional roll")]
        [Tooltip("Max roll (degrees) at full physical intensity, pull directly to the side. Sign " +
                 "guesses rig chirality — flip it in play if it leans the wrong way.")]
        [SerializeField] private float _maxLeanRollDegrees = 8f;
        [SerializeField] private float _leanSmoothTime = 0.35f;

        [Header("FOV Pull-In")]
        [Tooltip("Horizontal degrees at 16:9 the view narrows by at full intensity.")]
        [SerializeField] private float _fovPullInDegrees = 20f;

        [Header("Vignette — CorruptionT early stage, CombinedLateT late stage")]
        [SerializeField] private Color _cleanVignetteColor = Color.black;
        [Tooltip("Blood-dark red — ties the dread palette to the world's own red-star light shift.")]
        [SerializeField] private Color _dreadVignetteColor = new(0.25f, 0.02f, 0.02f);
        [SerializeField, Range(0f, 1f)] private float _vignetteCorruptionPeak = 0.35f;
        [SerializeField, Range(0f, 1f)] private float _vignetteVoidClosePeak = 0.92f;

        [Header("Vignette — heartbeat pulse (phase-locked to the actual heartbeat AudioSource clip)")]
        [Tooltip("How far ABOVE baseline the vignette punches on the thump. Scaled by HeartbeatIntensityT.")]
        [SerializeField, Range(0f, 0.6f)] private float _vignetteHeartbeatPulseAmount = 0.22f;
        [Tooltip("How far BELOW baseline the vignette dips between thumps — this is what makes the " +
                 "punch actually read as a punch instead of a plateau. Scaled by HeartbeatIntensityT.")]
        [SerializeField, Range(0f, 0.6f)] private float _vignetteHeartbeatDipAmount = 0.14f;

        [Tooltip("Manual compensation (seconds) for AudioSource.time's inherent DSP-buffer read " +
                 "delay — .time updates on the audio thread in buffer-sized steps and is read one " +
                 "Update() behind the actual sample, typically 15-40ms depending on buffer size. " +
                 "POSITIVE value shifts the read point FORWARD (compensates for .time lagging " +
                 "behind the real beat). Calibrate in-game: if the visual punch lands late, " +
                 "increase this; if it lands early, decrease it.")]
        [SerializeField, Range(-0.1f, 0.1f)] private float _heartbeatSyncOffsetSeconds = 0.02f;

        [Tooltip("Sharpness of the pulse peak — higher = narrower, more percussive punch " +
                 "around the exact beat instant instead of a wide plateau that reads as fuzzy.")]
        [SerializeField, Range(1f, 12f)] private float _heartbeatPulseSharpness = 5f;

        [Header("Monster threat (owl dive, hunter) — the same heartbeat vignette, driven by ThreatHeartbeat.Intensity (MAX with the void)")]
        [Tooltip("Vignette at the weakest active threat. Must sit clearly above the gameplay profile's own 0.25, " +
                 "or the compositor's MAX hides it.")]
        [SerializeField, Range(0f, 1f)] private float _threatVignetteFloor = 0.36f;
        [Tooltip("Vignette at full threat (contact); the heartbeat pulse rides on top.")]
        [SerializeField, Range(0f, 1f)] private float _threatVignettePeak = 0.6f;
        [Tooltip("Heartbeat punch added at full threat (the dip is 60% of it).")]
        [SerializeField, Range(0f, 0.5f)] private float _threatVignettePulse = 0.16f;

        [Header("Dither (IDitherFxService) — pure CorruptionT, maxes at CorruptionPeakRadius and stays there")]
        [SerializeField] private AnimationCurve _ditherCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f);

        [Header("Glitch (IGlitchFxService) — pure CorruptionT, maxes at CorruptionPeakRadius and stays there")]
        [SerializeField] private AnimationCurve _glitchCurve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);

        // ⚠️ URP: the HDRP CustomPassVolume holding the gameplay GlitchScreenPass is gone —
        // ResolveGlitchCustomPasses/SetGlitchCustomPassesEnabled below are no-ops, and
        // IGlitchFxService currently has no implementation — every call site already
        // null-conditionals (`_glitchFx?.…`), so glitch degrades silently rather than breaking.
        // Dither IS live: IDitherFxService (DitherFxService in Persistent) is read every frame
        // by DitherRendererFeature on Web_Renderer — the URP port of DitherCustomPass.

        [Header("Late Escalation Shape")]
        [Tooltip("Reserves the TOP fraction of CombinedLateT specifically for VoidCloseT to fill — " +
                 "without this, CriticalT alone hits 1.0 exactly at PullFull and VoidCloseT's growth " +
                 "gets clamped away to nothing right when it should matter most.")]
        [SerializeField, Range(0f, 1f)] private float _lateBoostReserve = 0.25f;

        [Header("Surrender Shock — one-shot glitch spike the instant physical control is stripped")]
        [SerializeField, Range(0f, 1f)] private float _surrenderGlitchSpike = 0.9f;
        [SerializeField] private float _surrenderGlitchHold = 0.15f;
        [SerializeField] private float _surrenderGlitchFade = 0.6f;

        public Vector3 ShakeOffset { get; private set; }
        public float LeanRollDegrees { get; private set; }
        public float FOVPullInDegrees { get; private set; }

        public float VoidLensStrength => _voidExposure != null ? _voidExposure.PullIntensity : 0f;
        public Vector3 VoidLensWorldPosition => _voidHorizon != null ? _voidHorizon.WorldPosition : Vector3.zero;
        public bool HasVoidLensSource => HasVoidSource;

        public bool HasVoidSource => _voidHorizon != null && _voidExposure != null;

        private VoidHorizon _voidHorizon;
        private VoidExposureState _voidExposure;
        private IDisposable _horizonSubscription;
        private IDisposable _exposureSubscription;

        private IDitherFxService _ditherFx;
        private IGlitchFxService _glitchFx;

        // 🫀 Exact clip measurements (Audacity), NOT tunable in the inspector — the clip
        // itself is final, and re-exposing these as fields invites someone "fixing" them
        // out of sync with the actual audio file. AudioSource.time already advances at
        // .pitch speed, so a single division against these constants stays phase-locked
        // at any pitch VoidDreadDirector applies — no separate pitch compensation needed.
        private const float HeartbeatClipDuration = 5.118f;
        private const float HeartbeatClipBeatCount = 5f;
        private const float HeartbeatClipFirstBeatTime = 0.133f;
        private const float HeartbeatClipPeriod = HeartbeatClipDuration / HeartbeatClipBeatCount;

        private float _leanRollVelocity;
        private bool _wasSurrendered;

        private float CorruptionT => _dreadDirector.CorruptionT;
        private float CriticalT => _dreadDirector.CriticalT;
        private float VoidCloseT => _dreadDirector.VoidCloseT;
        private float HeartbeatIntensityT => _dreadDirector.HeartbeatIntensityT;

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private bool _isActiveForLocalPlayer;

        public override void OnNetworkSpawn()
        {
            if (!IsOwner || !IsLocalPlayer)
            {
                enabled = false; // 🔒 Update() never runs at all for remote instances on this client
                return;
            }

            _isActiveForLocalPlayer = true;
            _compositor.Register(this);
            _globalVolumeCompositor.Register(this);

            _horizonSubscription = _registry.Value.Slot<VoidHorizon>().Bind(horizon => { _voidHorizon = horizon; return () => _voidHorizon = null; });

            _exposureSubscription = _registry.Value.Slot<VoidExposureState>().Bind(exposure => { _voidExposure = exposure; return () => _voidExposure = null; });

            _registry.Value.Register(this);
        }

        // 🔌 Unconditional, not gated on _isActiveForLocalPlayer — a disconnect/kick can
        // despawn this object at any point, including mid-spawn before the flag was ever
        // set (e.g. an exception partway through OnNetworkSpawn). ForceDreadFxOff() is
        // idempotent and safe to call even if EnableDreadFx() never ran.
        public override void OnNetworkDespawn()
        {
            _horizonSubscription?.Dispose();
            _exposureSubscription?.Dispose();
            _horizonSubscription = null;
            _exposureSubscription = null;

            if (_isActiveForLocalPlayer) _registry.Value.Unregister(this);
            _isActiveForLocalPlayer = false;
            _compositor.Unregister(this);
            _globalVolumeCompositor.Unregister(this);

            ForceDreadFxOff();
        }

        private void Update()
        {
            if (!_isActiveForLocalPlayer) return;

            // A ghost gets no dread shake, lean, FOV pull, vignette, dither or glitch (the pull ignores it anyway).
            if (PlayerGhost.LocalIsGhost)
            {
                ServiceLocator.TryResolve(out _ditherFx);
                _registry.Value.TryGetFirst(out _glitchFx);
                FadeOutVisualLayers();
                VignetteIntensity = 0f;
                return;
            }

            if (!HasVoidSource)
            {
                FadeOutVisualLayers();
                ApplyOwlOnlyVignette();
                return;
            }

            // 🩸 Small early contribution from CorruptionT (Awareness onward) blended in via Max
            // with the real PullIntensity (PullStart onward) — see class doc, "PHYSICAL, blended".
            float physicalT = Mathf.Max(_voidExposure.PullIntensity, CorruptionT * _earlyPhysicalWeight);

            TickShake(physicalT);
            TickLean(physicalT, _voidHorizon.WorldPosition);
            FOVPullInDegrees = physicalT * _fovPullInDegrees;

            float heartbeatPulse = TickHeartbeatPulse();
            ApplyVignette(heartbeatPulse);

            TickCorruptionPasses();
            TickSurrenderSpike();
        }

        private void ForceDreadFxOff()
        {
            VignetteIntensity = 0f;

            _ditherFx?.SetBaseIntensity(0f);
            _glitchFx?.SetBaseIntensity(0f);

            ShakeOffset = Vector3.zero;
            LeanRollDegrees = 0f;
            FOVPullInDegrees = 0f;
        }

        private void TickShake(float physicalT)
        {
            if (physicalT <= 0.001f)
            {
                ShakeOffset = Vector3.zero;
                return;
            }

            float t = Time.time * _shakeFrequency;
            float x = (Mathf.PerlinNoise(t, 0f) - 0.5f) * 2f;
            float y = (Mathf.PerlinNoise(0f, t) - 0.5f) * 2f;
            float z = (Mathf.PerlinNoise(t, t) - 0.5f) * 2f;
            ShakeOffset = new Vector3(x, y, z) * (_shakeAmplitude * physicalT);
        }

        private void TickLean(float physicalT, Vector3 voidWorldPosition)
        {
            float targetRoll = 0f;

            if (physicalT > 0.001f)
            {
                Vector3 toVoid = voidWorldPosition - transform.position;
                toVoid.y = 0f;

                if (toVoid.sqrMagnitude > 0.0001f)
                {
                    float sideAmount = Vector3.Dot(toVoid.normalized, transform.right);
                    targetRoll = -sideAmount * _maxLeanRollDegrees * physicalT;
                }
            }

            LeanRollDegrees = Mathf.SmoothDamp(LeanRollDegrees, targetRoll, ref _leanRollVelocity, _leanSmoothTime);
        }

        /// <summary>
        /// Reads the heartbeat AudioSource's own playback position instead of running an
        /// independent BPM ramp — guarantees the vignette thump lands on the exact same
        /// sample as the audible beat, at any pitch, with zero drift over a long session.
        /// Returns a SIGNED value: +1 at the instant of the beat, sweeping down through 0
        /// to a NEGATIVE floor between beats, so the caller can push the vignette both
        /// above AND below baseline instead of only ever bulging upward.
        ///
        /// 🩸 AudioSource.time is NOT sample-accurate in real time — it's updated on the audio
        /// thread in DSP-buffer-sized steps and read one Update() behind what's actually
        /// audible, typically 15-40ms of inherent lag depending on the platform's audio buffer
        /// size (Edit > Project Settings > Audio > DSP Buffer Size). _heartbeatSyncOffsetSeconds
        /// exists specifically to cancel that out — it is a real, measured hardware/engine
        /// delay, not a taste knob; calibrate it once in a built player (not the Editor, which
        /// often has different buffer settings) and leave it.
        /// </summary>
        private float TickHeartbeatPulse()
        {
            AudioSource source = _dreadDirector.HeartbeatSource;
            if (source == null || !source.isPlaying) return 0f;

            // Phase in [0,1), with 0 aligned to the clip's actual first-beat sample —
            // not the clip's t=0, since the beat itself sits 0.133s into the file. The sync
            // offset shifts the READ point forward to compensate for .time's own lag, so the
            // computed phase represents "now", not "a buffer-ago".
            float rawTime = source.time + _heartbeatSyncOffsetSeconds - HeartbeatClipFirstBeatTime;
            float phase = Mathf.Repeat(rawTime / HeartbeatClipPeriod, 1f);

            // Cosine-based: phase 0 → +1 (the thump), phase 0.5 → -1 (the trough). The
            // configurable exponent narrows the peak into a sharp, punctual punch instead of
            // the wide plateau a low exponent produces — a flat plateau is what reads as
            // "out of sync" even when the phase math is already exact.
            float cosine = Mathf.Cos(phase * Mathf.PI * 2f);
            float sign = Mathf.Sign(cosine);
            return sign * Mathf.Pow(Mathf.Abs(cosine), _heartbeatPulseSharpness);
        }

        private void ApplyVignette(float heartbeatPulse)
        {
            float owl = ThreatHeartbeat.Intensity;
            float baseIntensity = Mathf.Lerp(0f, _vignetteCorruptionPeak, CorruptionT);
            baseIntensity = Mathf.Lerp(baseIntensity, _vignetteVoidClosePeak, CombinedLateT());

            // 🫀 Signed pulse: positive half punches UP by _vignetteHeartbeatPulseAmount,
            // negative half dips DOWN by _vignetteHeartbeatDipAmount — asymmetric on purpose,
            // the dip stays smaller so baseline dread never fully disappears between beats.
            float pulseScale = heartbeatPulse >= 0f ? _vignetteHeartbeatPulseAmount : _vignetteHeartbeatDipAmount;
            float pulse = heartbeatPulse * pulseScale * HeartbeatIntensityT;

            // The compositor MAX-combines this with the profile base and other sources, so the dip never undercuts them.
            VignetteIntensity = Mathf.Max(Mathf.Clamp01(baseIntensity + pulse), ThreatVignette(owl, heartbeatPulse));
            VignetteColor = Color.Lerp(_cleanVignetteColor, _dreadVignetteColor, Mathf.Max(CorruptionT, owl));
        }

        /// <summary>No void around: only a monster threat can still race the heart, so its pulse alone drives the vignette.</summary>
        private void ApplyOwlOnlyVignette()
        {
            float owl = ThreatHeartbeat.Intensity;
            if (owl <= 0f) return;
            VignetteIntensity = Mathf.Max(VignetteIntensity, ThreatVignette(owl, TickHeartbeatPulse()));
            VignetteColor = Color.Lerp(_cleanVignetteColor, _dreadVignetteColor, owl);
        }

        /// <summary>Monster threat vignette: floor..peak by intensity, plus the heartbeat punch/dip scaled by it.</summary>
        private float ThreatVignette(float threat, float beat)
        {
            if (threat <= 0f) return 0f;
            float pulse = beat * _threatVignettePulse * (beat >= 0f ? 1f : 0.6f) * threat;
            float fadeIn = Mathf.Clamp01(threat / 0.15f); // no pop when a threat starts or fades out
            return Mathf.Clamp01(Mathf.Lerp(_threatVignetteFloor, _threatVignettePeak, threat) * fadeIn + pulse);
        }

        // 🔒 Re-resolves every tick instead of caching once — a stale IGlitchFxService
        // reference (pointing at a Cleanup()'d/orphaned CustomPass after a Setup()/
        // Cleanup() race between two GlitchScreenPass instances on this client, e.g.
        // another player joining) would otherwise silently eat every SetBaseIntensity/
        // TriggerSpike call with no error — exactly "sliders don't do anything." The
        // dictionary lookup is cheap (ConcurrentDictionary.TryGetValue); this is not.
        private void TickCorruptionPasses()
        {
            ServiceLocator.TryResolve(out _ditherFx);
            _registry.Value.TryGetFirst(out _glitchFx); // runtime pass, not an eternal service

            _ditherFx?.SetBaseIntensity(_ditherCurve.Evaluate(CorruptionT));
            _glitchFx?.SetBaseIntensity(_glitchCurve.Evaluate(CorruptionT));
        }

        // Reserves the top _lateBoostReserve fraction specifically for VoidCloseT — CriticalT
        // alone caps at (1 - reserve), not at 1.0, so VoidCloseT has real headroom to push the
        // final stretch instead of being clamped away the instant it leaves zero.
        private float CombinedLateT()
        {
            float criticalContribution = CriticalT * (1f - _lateBoostReserve);
            float voidCloseContribution = VoidCloseT * _lateBoostReserve;
            return Mathf.Clamp01(criticalContribution + voidCloseContribution);
        }

        private void TickSurrenderSpike()
        {
            bool isSurrendered = _voidExposure.IsSurrendered;

            if (isSurrendered && !_wasSurrendered)
                _glitchFx?.TriggerSpike(_surrenderGlitchSpike, _surrenderGlitchHold, _surrenderGlitchFade);

            _wasSurrendered = isSurrendered;
        }

        private void FadeOutVisualLayers()
        {
            ShakeOffset = Vector3.zero;
            LeanRollDegrees = Mathf.SmoothDamp(LeanRollDegrees, 0f, ref _leanRollVelocity, _leanSmoothTime);
            FOVPullInDegrees = 0f;

            float fade = Time.deltaTime * 0.5f;
            VignetteIntensity = Mathf.MoveTowards(VignetteIntensity, 0f, fade);

            _ditherFx?.SetBaseIntensity(0f);
            _glitchFx?.SetBaseIntensity(0f);
        }
    }
}