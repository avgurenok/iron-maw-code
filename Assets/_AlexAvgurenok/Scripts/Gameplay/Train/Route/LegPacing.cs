using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Dramatic phase of a leg, from its progress. Systems react to the phase or to the tension number.</summary>
    public enum LegPacingPhase : byte
    {
        /// <summary>Docked, departing, arriving, or before the session starts.</summary>
        None,
        /// <summary>Just left the station: quiet.</summary>
        Departure,
        /// <summary>The middle of the leg: the window to stop and search.</summary>
        Explore,
        /// <summary>The threat closes in.</summary>
        Pressure,
        /// <summary>The run to the next station.</summary>
        FinalApproach,
    }

    /// <summary>Leg pacing tuning (LegRulesSO). Tension = authored curve by leg progress minus reactive relief.</summary>
    [Serializable]
    public class LegPacingSettings
    {
        [Tooltip("Tension 0..1 by leg progress 0..1 (from the exit gate to the arrival trigger).")]
        public AnimationCurve TensionByProgress = new(
            new Keyframe(0f, 0.1f), new Keyframe(0.3f, 0.3f), new Keyframe(0.65f, 0.6f),
            new Keyframe(0.8f, 0.9f), new Keyframe(1f, 1f));

        [Header("Phases (leg progress)")]
        [Range(0f, 1f)] public float ExploreFrom = 0.15f;
        [Range(0f, 1f)] public float PressureFrom = 0.6f;
        [Range(0f, 1f)] public float FinalApproachFrom = 0.75f;

        [Header("Relief")]
        [Tooltip("Each crew death on the leg takes this much tension away at once...")]
        [Range(0f, 1f)] public float ReliefPerDeath = 0.35f;
        [Tooltip("...and the relief fades back to 0 over this many seconds.")]
        [Min(1f)] public float ReliefFadeSeconds = 90f;
        [Tooltip("Relief never goes above this.")]
        [Range(0f, 1f)] public float MaxRelief = 0.6f;

        public LegPacingPhase PhaseAt(float progress) =>
            progress >= FinalApproachFrom ? LegPacingPhase.FinalApproach
            : progress >= PressureFrom ? LegPacingPhase.Pressure
            : progress >= ExploreFrom ? LegPacingPhase.Explore
            : LegPacingPhase.Departure;
    }

    /// <summary>
    /// Server-side pacing of one leg: tension rises along the authored curve as the train covers the leg, and drops
    /// for a while after a crew death so a crew in trouble gets a breath instead of a pile-on. Pure: StationDirector
    /// feeds progress, deaths and dt, and replicates the result.
    /// </summary>
    public sealed class LegPacing
    {
        private readonly LegPacingSettings _settings;
        private float _relief;

        public LegPacing(LegPacingSettings settings) => _settings = settings ?? new LegPacingSettings();

        public LegPacingSettings Settings => _settings;
        public float Tension { get; private set; }
        public float Relief => _relief;

        public void BeginLeg()
        {
            _relief = 0f;
            Tension = Mathf.Clamp01(_settings.TensionByProgress.Evaluate(0f));
        }

        public void OnCrewDeath() => _relief = Mathf.Min(_settings.MaxRelief, _relief + _settings.ReliefPerDeath);

        public float Tick(float progress, float dt)
        {
            _relief = Mathf.Max(0f, _relief - _settings.ReliefPerDeath / _settings.ReliefFadeSeconds * dt);
            Tension = Mathf.Clamp01(_settings.TensionByProgress.Evaluate(Mathf.Clamp01(progress)) - _relief);
            return Tension;
        }
    }
}
