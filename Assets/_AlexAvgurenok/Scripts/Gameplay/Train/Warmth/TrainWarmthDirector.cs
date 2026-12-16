using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Single source of truth for "how far the LOCAL player has drifted from the train's warmth".
    /// Sibling in spirit to VoidDreadDirector: computes staged 0-1 values once, every consumer
    /// (post FX, audio, future systems) reads them instead of duplicating threshold math.
    ///
    /// Why local, not the replicated NetworkVariable:
    /// TrainProximityService ticks 5×/sec on the server. That is exactly right for gameplay
    /// truth (monster spawn, hysteresis) and exactly wrong for a continuous exposure/colour
    /// ramp — 200 ms steps read as stuttering post-processing. So the split is:
    ///   • CONTINUOUS channels (ChillT/DimT/SeveredT) — computed here, every frame, locally.
    ///   • DISCRETE events (tier crossings, severance) — taken from the server's replicated
    ///     TierIndex, so a threshold click can never disagree with an actual Hunter spawn.
    /// Both use the same TrainDistanceSampler math, so they never drift more than one tick.
    ///
    /// Staged, not one big ramp:
    /// Fear here works by SUBTRACTION and by layers arriving in order, not by intensity:
    ///   ChillT   — colour temperature, train's low end, first breath. Onset BEFORE tier 1.
    ///   DimT     — exposure, fog closing in, world muffling. Spans tier 1 → tier 2.
    ///   SeveredT — colour death, train ambience gone. Spans tier 2 → tier 3.
    /// Each saturates at its own tier boundary so the player can feel discrete "floors".
    ///
    /// A stage's ramp is deliberately back-loaded (per-stage exponent, see Shaping): mid-zone must
    /// still look and sound like the zone the player is actually in. A linear ramp spends half its
    /// budget by the middle of Danger, which reads as "the picture died on entry and stopped saying
    /// anything after" — the floors blur into one long fade, and the player spends the run staring
    /// at an already-drained screen with nothing left to threaten them.
    ///
    /// Owner-gated NetworkBehaviour on the player prefab root: remote instances disable
    /// themselves outright, and only the owner registers in IRuntimeRegistry — so any FX
    /// component that resolves TrainWarmthDirector always gets the local player's own. ❄️
    /// </summary>
    [DefaultExecutionOrder(-90)] // after PlayerTrainProximity (-100), before every FX consumer
    public class TrainWarmthDirector : NetworkBehaviour, IRuntimable
    {
        [Header("Sources")]
        [Tooltip("Same player. Only the discrete server tier is read from here, not the distance.")]
        [SerializeField, RequiredValue] private PlayerTrainProximity _proximity;

        [Tooltip("Same asset as TrainProximityService; thresholds must match.")]
        [SerializeField, RequiredValue] private TrainProximityConfig _config;

        [Header("Onset")]
        [Tooltip("Fraction of the first threshold where ChillT starts rising. 0.65 with a 60 m threshold = " +
                 "first cold cues from 39 m. The warning must arrive BEFORE the punishment.")]
        [SerializeField, Range(0.1f, 1f)] private float _chillOnsetFraction = 0.65f;

        [Header("Shaping")]
        [Tooltip("Applied to every raw linear ramp. Endpoints are fixed (0,0) to (1,1); only the shape between changes.")]
        [SerializeField] private AnimationCurve _easeCurve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);

        // One curve sets the shared character; each stage's exponent decides how much of its zone stays cheap.
        // Result = Pow(curve(t), exp): 1 = curve as is, 2.5 = mid-zone costs ~18% and most of the effect lands in the last quarter.

        [Tooltip("Exponent for ChillT. Keep near 1: it is the WARNING and must arrive early and in full.")]
        [SerializeField, Range(1f, 4f)] private float _chillExponent = 1f;

        [Tooltip("Exponent for DimT (tier 1 to tier 2). The longest zone and it must stay walkable for coal runs. " +
                 "Raise this if mid-Danger already reads as Critical.")]
        [SerializeField, Range(1f, 4f)] private float _dimExponent = 2.5f;

        [Tooltip("Exponent for SeveredT (tier 2 to tier 3). Keep below Dim: the fall here must feel inevitable " +
                 "throughout, not only at the threshold.")]
        [SerializeField, Range(1f, 4f)] private float _severedExponent = 2f;

        [Tooltip("Exponential distance smoothing (1/sec). Filters physics and train-motion jitter but must stay FAST: " +
                 "players learn 'step back = warmer' only if the return reads instantly.")]
        [SerializeField, Min(1f)] private float _distanceSmoothing = 8f;

        [Tooltip("Inside any boarding zone warmth is forced to full with no ramp; guards against geometry edge cases.")]
        [SerializeField] private bool _forceWarmWhenAboard = true;

        /// <summary>Same tier config as TrainProximityService. Serialized, so valid on any instance.</summary>
        public TrainProximityConfig Config => _config;

        /// <summary>Smoothed local distance to the nearest point of the train body, in meters.</summary>
        public float DistanceMeters { get; private set; }

        /// <summary>0-1 approaching the first threshold: color temperature, train low end, first breath.</summary>
        public float ChillT { get; private set; }

        /// <summary>0-1 between tier 1 and tier 2: exposure, fog, world muffling.</summary>
        public float DimT { get; private set; }

        /// <summary>0-1 between tier 2 and tier 3: color death, train ambience fades.</summary>
        public float SeveredT { get; private set; }

        /// <summary>Server tier; the only truth for discrete events.</summary>
        public int TierIndex => _proximity != null ? _proximity.TierIndex : 0;

        /// <summary>Tier where severance begins; consumers use it for crossing edge detection.</summary>
        public int SeveredTierIndex => _config.SeveredTierIndex;

        /// <summary>The player has officially lost the hearth: silence, voice degradation, the hunt.</summary>
        public bool IsSevered => TierIndex >= SeveredTierIndex;

        /// <summary>Currently inside a boarding zone.</summary>
        public bool IsAboard { get; private set; }

        /// <summary>Nearest point on the train body; used to position the compass loop.</summary>
        public Vector3 NearestTrainPoint { get; private set; }

        /// <summary>Meters behind the tail. Independent of tiers; see TrainLagState.</summary>
        public float BehindMeters { get; private set; }

        /// <summary>Replicated lag state; the server is the only source.</summary>
        public TrainLagState LagState => _proximity != null ? _proximity.LagState : TrainLagState.None;

        /// <summary>True while TrainAuthority is resolved; otherwise all values decay to zero.</summary>
        public bool HasTrain => _trainAuthority != null;

        /// <summary>
        /// This instance belongs to the LOCAL player. FX siblings on the same prefab must check this flag
        /// instead of resolving the director via the registry: every player's prefab lives on each client,
        /// and all of them would find the same local director, giving four writers to one global Volume.
        /// </summary>
        public bool IsLocalAuthority => _isActiveForLocalPlayer;

        /// <summary>Discrete threshold crossing in EITHER direction. Args: previousTier, newTier.</summary>
        public event Action<int, int> OnTierCrossed;

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private TrainAuthority _trainAuthority;
        private IDisposable _trainSubscription;
        private Vector3[] _bodySamples;
        private bool _isActiveForLocalPlayer;
        private bool _hasSeededDistance;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            if (!IsOwner || !IsLocalPlayer)
            {
                enabled = false; // No local orchestration for remote instances on this client.
                return;
            }

            _isActiveForLocalPlayer = true;
            _bodySamples = new Vector3[Mathf.Max(2, _config.TrainBodySampleCount)];

            _registry.Value.Register(this);

            _trainSubscription = _registry.Value.Slot<TrainAuthority>().Bind(train => { _trainAuthority = train; return () => _trainAuthority = null; });

            _proximity.OnTierChanged += HandleTierChanged;
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();

            if (!_isActiveForLocalPlayer) return;
            _isActiveForLocalPlayer = false;

            _proximity.OnTierChanged -= HandleTierChanged;
            _trainSubscription?.Dispose();
            _trainSubscription = null;

            ForceWarmthFull();
            _registry.Value.Unregister(this);
        }

        private void Update()
        {
            if (!_isActiveForLocalPlayer) return;

            if (_trainAuthority == null)
            {
                DecayToWarm();
                return;
            }

            TickDistance();
            ComputeStages();
        }

        private void TickDistance()
        {
            IsAboard = _trainAuthority.IsInsideAnyBoardingZone(transform.position);

            int sampleCount = TrainDistanceSampler.SampleBody(
                _trainAuthority, _config.TrainBodyLengthMeters, _config.OffsetAnchorAlongBody, _bodySamples);

            var relative = TrainDistanceSampler.Resolve(_bodySamples, sampleCount, transform.position);
            NearestTrainPoint = relative.ClosestPoint;
            BehindMeters = relative.BehindMeters;

            float rawDistance = _forceWarmWhenAboard && IsAboard
                ? 0f
                : TrainDistanceSampler.ToEffectiveDistance(
                    relative, _config.AheadAllowanceMultiplier, _config.BehindAllowanceMultiplier);

            if (!_hasSeededDistance)
            {
                // Snap the first valid sample; otherwise spawning aboard would play the whole chill in reverse.
                _hasSeededDistance = true;
                DistanceMeters = rawDistance;
                return;
            }

            DistanceMeters = Mathf.Lerp(DistanceMeters, rawDistance, 1f - Mathf.Exp(-_distanceSmoothing * Time.deltaTime));
        }

        private void ComputeStages()
        {
            float firstThreshold = _config.GetTierMinDistance(1);
            float secondThreshold = _config.GetTierMinDistance(2);

            // Severed range starts at the PREVIOUS tier, not a hardcoded 2-3; with SeveredTierIndex = 2
            // the ramp endpoints would otherwise coincide and SeveredT would stay 0.
            float severedThreshold = _config.GetTierMinDistance(_config.SeveredTierIndex);
            float severedStart = _config.GetTierMinDistance(_config.SeveredTierIndex - 1);

            ChillT = Ease(Mathf.InverseLerp(firstThreshold * _chillOnsetFraction, firstThreshold, DistanceMeters), _chillExponent);
            DimT = Ease(Mathf.InverseLerp(firstThreshold, secondThreshold, DistanceMeters), _dimExponent);
            SeveredT = Ease(Mathf.InverseLerp(severedStart, severedThreshold, DistanceMeters), _severedExponent);
        }

        /// <summary>
        /// Shared curve plus a per-stage exponent. Endpoints are fixed (Pow(0)=0, Pow(1)=1), so tier
        /// boundaries still match server thresholds; the exponent only shifts WHEN the effect ramps up.
        /// </summary>
        private float Ease(float linearT, float exponent)
        {
            float shaped = _easeCurve.Evaluate(Mathf.Clamp01(linearT));
            return exponent <= 1.001f ? shaped : Mathf.Pow(Mathf.Clamp01(shaped), exponent);
        }

        private void DecayToWarm()
        {
            float step = Time.deltaTime * 0.5f;
            ChillT = Mathf.MoveTowards(ChillT, 0f, step);
            DimT = Mathf.MoveTowards(DimT, 0f, step);
            SeveredT = Mathf.MoveTowards(SeveredT, 0f, step);
        }

        private void ForceWarmthFull()
        {
            ChillT = 0f;
            DimT = 0f;
            SeveredT = 0f;
            DistanceMeters = 0f;
            IsAboard = true;
        }

        private void HandleTierChanged(int previousTier, int newTier) => OnTierCrossed?.Invoke(previousTier, newTier);

#if UNITY_EDITOR

        /// <summary>
        /// Shows the three stage values and local distance vs server tier, which must agree within one server tick.
        /// </summary>
        private void OnDrawGizmosSelected()
        {
            if (!Application.isPlaying || !_isActiveForLocalPlayer) return;

            Gizmos.color = Color.Lerp(Color.cyan, Color.red, SeveredT);
            Gizmos.DrawLine(transform.position, NearestTrainPoint);
            Gizmos.DrawWireSphere(NearestTrainPoint, 0.5f);

            var style = new UnityEngine.GUIStyle(UnityEditor.EditorStyles.boldLabel)
            { normal = { textColor = Color.white } };

            UnityEditor.Handles.Label(transform.position + Vector3.up * 3.2f,
                $"d {DistanceMeters:0.0} m   tier {TierIndex}{(IsSevered ? " SEVERED" : "")}\n" +
                $"chill {ChillT:0.00}   dim {DimT:0.00}   severed {SeveredT:0.00}\n" +
                $"aboard {IsAboard}", style);
        }

#endif
    }
}