using System;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Lag axis — deliberately NOT a tier. A tier implies the player controls the value; when the train
    /// outruns a sprint the lag grows on its own. Hence three crisp states aimed at the crew, not the straggler.
    /// Values are explicit and append-only: Unity serializes enums by index.
    /// </summary>
    public enum TrainLagState
    {
        None = 0,
        Trailing = 1,
        Lost = 2,
    }

    /// <summary>
    /// One distance layer from the train: the distance (meters) at which this tier becomes active, plus a
    /// readable name for debug/audio/FX hooks. Pure data; hysteresis and tier selection live in TrainProximityService.
    /// </summary>
    [Serializable]
    public struct ProximityTierDefinition
    {
        [Tooltip("Tier name for debugging and as a key for future audio/FX systems (e.g. 'Warning', 'Danger').")]
        public string Name;

        [Tooltip("The tier is active when the distance from the train is >= this value (meters). Tier 0 must be 0.")]
        [Min(0f)] public float MinDistance;
    }

    /// <summary>
    /// Distance tiers from the train, sorted by ascending MinDistance. Adding a layer needs no code changes.
    /// Tier 0 ("Safe") is implicit and not stored here: it means "closer than the first listed tier".
    /// </summary>
    [CreateAssetMenu(fileName = "TrainProximityConfig", menuName = "IronMaw/Train Proximity Config")]
    public class TrainProximityConfig : ScriptableObject
    {
        [Tooltip(
            "Distance tiers, MUST be in ascending MinDistance order. Resulting tier index 0 means " +
            "'closer than the first entry here' (fully safe, needs no entry). Each following array " +
            "element is the next, stricter tier.")]
        [SerializeField]
        private ProximityTierDefinition[] _tiers = new[]
        {
            new ProximityTierDefinition { Name = "Warning", MinDistance = 60f },
            new ProximityTierDefinition { Name = "Danger", MinDistance = 110f },
            new ProximityTierDefinition { Name = "Critical", MinDistance = 160f },
        };

        [Header("Hysteresis")]
        [Tooltip(
            "Meters the player must step back INSIDE a tier threshold before the tier downgrades. " +
            "Without it a player standing exactly on the border flickers between tiers every tick " +
            "(including sound/FX), which reads as a bug, not atmosphere.")]
        [SerializeField, Min(0f)] private float _downgradeHysteresisMeters = 5f;

        [Header("Train Body Geometry")]
        [Tooltip(
            "FULL consist length in meters along the path, tail to nose. Distance is measured to the " +
            "WHOLE body, not the anchor point; otherwise a player in the cab or the rear car counts as " +
            "'far from the train' while sitting in the safest room in the game. Update when adding cars.")]
        [SerializeField, Min(1f)] private float _trainBodyLengthMeters = 40f;

        [Tooltip(
            "Where TrainAuthority.CurrentPathOffset sits along the consist, measured FROM THE TAIL. " +
            "0 = anchor at the tail (body extends forward only), 0.5 = middle (at the coupling, current case), " +
            "1 = at the nose (body extends backward only). This is a fact about the train implementation, " +
            "not a design knob: if the anchor ever moves, change it here instead of tweaking the length.")]
        [SerializeField, Range(0f, 1f)] private float _offsetAnchorAlongBody = 0.5f;

        [Tooltip(
            "How many points to sample along the body. 2 = straight tail-to-nose line (errs toward the " +
            "inside of curves); 6 is more than enough for two cars on any radius.")]
        [SerializeField, Range(2, 16)] private int _trainBodySampleCount = 6;

        [Header("Directional Cost")]
        [Tooltip(
            "How many times farther the player may go AHEAD along the tracks for the same tier. Going ahead " +
            "recovers by itself: the train drives toward you, just wait. Punishing scouting ahead like " +
            "straying sideways would forbid the best co-op tactic in the game.")]
        [SerializeField, Range(1f, 8f)] private float _aheadAllowanceMultiplier = 3f;

        [Tooltip(
            "How many times CLOSER the threshold is behind. 0.5 = every meter of lag counts as two. " +
            "Keep it low: when the train outruns a sprint, lag doesn't recover at all. " +
            "Remember the rear tiers are mostly cosmetic; the real signal is below.")]
        [SerializeField, Range(0.15f, 1f)] private float _behindAllowanceMultiplier = 0.5f;

        [Header("Left Behind (separate axis, NOT a tier)")]
        [Tooltip(
            "Meters behind the tail at which the player officially falls behind. NOT a gradient: a tier " +
            "implies player control, while lag grows on its own even at full sprint. Hence a binary alarm " +
            "and a cue to pull the brake, not a hunter.")]
        [SerializeField, Min(1f)] private float _trailingMeters = 20f;

        [Tooltip(
            "Meters after which catching up on foot is impossible even with adrenaline. From here the only " +
            "way out is CREWMATE action: brake or hook. The signal must target the crew, not the straggler.")]
        [SerializeField, Min(1f)] private float _lostMeters = 70f;

        [Header("Severance")]
        [Tooltip(
            "Tier at which the player counts as 'cut off from the hearth': silence, voice degradation, " +
            "Hunter spawn. Single source of truth for FX, audio and voice chat — keep it here, not in " +
            "three different components.")]
        [SerializeField, Min(1)] private int _severedTierIndex = 3;

        public IReadOnlyList<ProximityTierDefinition> Tiers => _tiers;
        public float DowngradeHysteresisMeters => _downgradeHysteresisMeters;
        public float TrainBodyLengthMeters => _trainBodyLengthMeters;
        public float OffsetAnchorAlongBody => _offsetAnchorAlongBody;
        public int TrainBodySampleCount => _trainBodySampleCount;
        public float AheadAllowanceMultiplier => _aheadAllowanceMultiplier;
        public float BehindAllowanceMultiplier => _behindAllowanceMultiplier;
        public float TrailingMeters => _trailingMeters;
        public float LostMeters => _lostMeters;
        public int SeveredTierIndex => _severedTierIndex;

        /// <summary>Lag state from meters behind the tail. Independent of tiers.</summary>
        public TrainLagState ResolveLagState(float behindMeters)
        {
            if (behindMeters >= _lostMeters) return TrainLagState.Lost;
            if (behindMeters >= _trailingMeters) return TrainLagState.Trailing;
            return TrainLagState.None;
        }

        /// <summary>Tier 0 is the safe zone below the first stored threshold.</summary>
        public int SafeTierIndex => 0;

        /// <summary>The strictest tier is the last array element (index = Tiers.Count).</summary>
        public int MaxTierIndex => _tiers.Length;

        /// <summary>Tier name by index, for debugging/logs. Index 0 = "Safe".</summary>
        public string GetTierName(int tierIndex)
        {
            if (tierIndex <= 0) return "Safe";
            int arrayIndex = tierIndex - 1;
            return arrayIndex >= 0 && arrayIndex < _tiers.Length ? _tiers[arrayIndex].Name : "Unknown";
        }

        /// <summary>
        /// Tier entry threshold (meters); tier 0 = 0. Indices past the last are clamped — local FX build
        /// continuous ramps from these and must not break if a designer removes a tier from the asset.
        /// </summary>
        public float GetTierMinDistance(int tierIndex)
        {
            if (tierIndex <= 0 || _tiers.Length == 0) return 0f;
            int arrayIndex = Mathf.Clamp(tierIndex - 1, 0, _tiers.Length - 1);
            return _tiers[arrayIndex].MinDistance;
        }

        private void OnValidate()
        {
            for (int i = 1; i < _tiers.Length; i++)
            {
                if (_tiers[i].MinDistance <= _tiers[i - 1].MinDistance)
                    Debug.LogWarning(
                        $"[{nameof(TrainProximityConfig)}] '{name}': tier '{_tiers[i].Name}' MinDistance " +
                        $"({_tiers[i].MinDistance}) must be strictly greater than the previous tier " +
                        $"'{_tiers[i - 1].Name}' ({_tiers[i - 1].MinDistance}). Tiers must ascend.", this);
            }

            if (_severedTierIndex > _tiers.Length)
                Debug.LogWarning(
                    $"[{nameof(TrainProximityConfig)}] '{name}': SeveredTierIndex ({_severedTierIndex}) is higher " +
                    $"than the highest tier ({_tiers.Length}) — severance will never trigger.", this);
        }
    }
}
