using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The single knob for the game's PSX-style animation frame rate.
    /// Asset: Settings/RetroAnimationSettings (Preloaded Assets): the static RetroAnimationClock needs it before any scene object exists.
    /// </summary>
    [CreateAssetMenu(fileName = "RetroAnimationSettings", menuName = "IRON MAW/Retro Animation Settings")]
    public class RetroAnimationSettings : PreloadedSettings<RetroAnimationSettings>
    {
        [Tooltip("How many times per second character poses, IK and procedural offsets update. " +
                 "0 = every frame (retro stepping off). PS1 games ran at 10-15.")]
        [SerializeField, Range(0f, 60f)] private float _stepsPerSecond = 12f;

        [Tooltip("Whether to step the LOCAL player's held-item sway/bob (viewmodel). Off by default: " +
                 "a stepped item right in front of the screen reads as low FPS. Remote players' items always step.")]
        [SerializeField] private bool _stepViewmodel;

        public float StepsPerSecond => _stepsPerSecond;
        public bool StepViewmodel => _stepViewmodel;
    }
}
