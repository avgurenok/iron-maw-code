using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// How "present" the Persecutor is for the player's senses: 0 = imperceptible (infinitely far away),
    /// 1 = fully real. Presentation only: it reads replicated monster data and never writes any, so every
    /// machine derives the same value and gameplay (pull, lethal check) is never affected.
    ///
    /// Rule: hidden while the monster is still getting onto the station "roof" (Lurk, Climb, Mantle),
    /// revealed gradually over the roof walk, fully real from the fall onward. To change the rule, edit
    /// ComputeTarget only; nothing else in the project knows about monster states.
    /// </summary>
    [Serializable]
    public sealed class VoidPresence
    {
        [Tooltip("Master switch. When off, presence is always 1 and the monster is perceived at its real distance.")]
        [SerializeField] private bool _enabled = true;

        [Tooltip("Reveal shape over the roof walk: X = walk progress (0..1), Y = presence (0..1).")]
        [SerializeField] private AnimationCurve _revealCurve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);

        [Tooltip("Smoothing time in seconds. Hides jumps when the target changes abruptly, " +
                 "e.g. the train pulls into a station while the monster is still on the roof.")]
        [SerializeField, Min(0f)] private float _smoothTime = 0.5f;

        private float _value = 1f;
        private float _velocity;
        private bool _initialized;

        /// <summary>0 = imperceptible, 1 = fully real.</summary>
        public float Value => _value;

        /// <summary>Call on (re)spawn so a pooled object never carries presence over from the previous leg.</summary>
        public void Reset()
        {
            _value = 1f;
            _velocity = 0f;
            _initialized = false;
        }

        public void Tick(PersecutorMonster monster, float deltaTime)
        {
            // No plan yet (network state not synced): stay "real" and wait, so a late joiner
            // never sees a fade from the wrong starting value.
            if (!_enabled || monster == null || !monster.HasPlan)
            {
                Reset();
                return;
            }

            float target = ComputeTarget(monster);

            // First valid frame: snap, so joining mid-leg does not replay a fade.
            if (!_initialized)
            {
                _value = target;
                _initialized = true;
                return;
            }

            _value = Mathf.SmoothDamp(_value, target, ref _velocity, _smoothTime, Mathf.Infinity, deltaTime);
        }

        private float ComputeTarget(PersecutorMonster monster)
        {
            switch (monster.State)
            {
                case PersecutorState.Lurk:
                case PersecutorState.Climb:
                case PersecutorState.Mantle:
                    return 0f;

                case PersecutorState.RoofWalk:
                    {
                        PersecutorLegPlan plan = monster.Plan;
                        // The roof walk starts exactly where the mantle ends.
                        float start = plan.WallOffset + monster.MantleForward;
                        float length = plan.RoofEndOffset - start;
                        if (length <= 0.01f) return 1f;

                        float progress = Mathf.Clamp01((monster.PathOffset - start) / length);
                        return Mathf.Clamp01(_revealCurve.Evaluate(progress));
                    }

                default:
                    return 1f;
            }
        }
    }
}