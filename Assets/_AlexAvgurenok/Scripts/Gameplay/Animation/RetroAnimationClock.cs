using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Global retro animation clock. Everything that visually moves a character (body Animator,
    /// hand/lean IK, held-item sway, blinking) updates ONLY on frames where Ticked is true and
    /// holds its pose in between.
    /// One shared tick (not per-system timers) keeps the IK hand and its held item snapping on the
    /// same frame, so the item never drifts out of a frozen palm.
    /// The tick is evaluated lazily once per frame, so script execution order does not matter.
    /// Rate lives in RetroAnimationSettings.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class RetroAnimationClock
    {
        private static int _evaluatedFrame = -1;
        private static bool _ticked;
        private static float _stepDeltaTime;
        private static float _phase;
        private static float _sinceLastStep;

        public static RetroAnimationSettings Settings => RetroAnimationSettings.Instance;

        /// <summary>True on the frame a new retro step occurs.</summary>
        public static bool Ticked { get { Evaluate(); return _ticked; } }

        /// <summary>Real time since the previous step; fed to Animator.Update so animation runs at true speed, just less often.</summary>
        public static float StepDeltaTime { get { Evaluate(); return _stepDeltaTime; } }

        public static bool StepViewmodel => Settings.StepViewmodel;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() // Enter Play Mode without domain reload
        {
            _evaluatedFrame = -1;
            _ticked = false;
            _stepDeltaTime = 0f;
            _phase = 0f;
            _sinceLastStep = 0f;
        }

        private static void Evaluate()
        {
            int frame = Time.frameCount;
            if (frame == _evaluatedFrame) return;
            _evaluatedFrame = frame;

            float dt = Time.deltaTime;
            _sinceLastStep += dt;

            float rate = Settings.StepsPerSecond;
            if (rate <= 0f)
            {
                _ticked = dt > 0f;
                _stepDeltaTime = _sinceLastStep;
                _sinceLastStep = 0f;
                return;
            }

            float interval = 1f / rate;
            _phase += dt;
            if (_phase < interval)
            {
                _ticked = false;
                _stepDeltaTime = 0f;
                return;
            }

            // After a hitch, take one big step instead of a burst of catch-up ticks.
            _phase -= interval;
            if (_phase >= interval) _phase = 0f;

            _ticked = true;
            _stepDeltaTime = _sinceLastStep;
            _sinceLastStep = 0f;
        }
    }
}
