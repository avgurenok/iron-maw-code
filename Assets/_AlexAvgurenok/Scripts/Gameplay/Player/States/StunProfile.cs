using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Presentation of one kind of stun on the victim's own screen and body: darkness, hold/fade, heavy breath, shake.
    /// Every stun source (knife, Hunter, Owl) owns one of these and hands it to <see cref="PlayerStunFeedback.Play"/>;
    /// sources differ only in the numbers.
    /// </summary>
    [Serializable]
    public sealed class StunProfile
    {
        [Tooltip("How dark the screen gets (1 = black).")]
        [Range(0f, 1f)] public float Darkness = 1f;

        [Tooltip("Seconds the screen holds at full darkness before fading in.")]
        [Min(0f)] public float HoldSeconds = ScreenStunFX.DefaultHoldSeconds;

        [Tooltip("Seconds the darkness takes to fade back in.")]
        [Min(0.05f)] public float FadeSeconds = ScreenStunFX.DefaultFadeSeconds;

        [Tooltip("Seconds of heavy breathing.")]
        [Min(0f)] public float BreathSeconds = 1f;

        [Tooltip("Peak camera shake offset (m). 0 = none. Adrenalin's constant tremor is 0.015.")]
        [Min(0f)] public float ShakeAmplitude = 0.05f;

        [Tooltip("Seconds until the shake has fully died. It falls off logarithmically: most of it is gone early.")]
        [Min(0.05f)] public float ShakeSeconds = 0.5f;

        /// <summary>Copy whose fade and breath last <paramref name="seconds"/> (server-chosen stun length) and whose hold is at least <paramref name="minHoldSeconds"/>.</summary>
        public StunProfile Timed(float seconds, float minHoldSeconds = 0f)
        {
            var copy = (StunProfile)MemberwiseClone();
            copy.FadeSeconds = Mathf.Max(0.05f, seconds);
            copy.BreathSeconds = Mathf.Max(0f, seconds);
            copy.HoldSeconds = Mathf.Max(HoldSeconds, minHoldSeconds);
            return copy;
        }
    }
}
