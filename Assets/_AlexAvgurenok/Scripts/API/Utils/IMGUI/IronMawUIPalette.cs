using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// Single source of truth for the game's two-pole colour language.
    /// Healthy = the train's light. Corrupted = what happens when it goes out. 🩸
    /// Everything else is a derivation of those two — never introduce a third hue here.
    /// </summary>
    public static class IronMawUIPalette
    {
        // ─── Poles ────────────────────────────────────────────────────────────────

        /// <summary>#D9EBFF — cold institutional light. Primary readable text.</summary>
        public static readonly Color Healthy = new(0.851f, 0.922f, 1f, 1f);

        /// <summary>#59000D — venous, near-black red. Fills, borders, bar backgrounds.</summary>
        public static readonly Color Corrupted = new(0.349f, 0f, 0.051f, 1f);

        /// <summary>
        /// #D9001F — Corrupted lifted to text-legible luminance (same hue/sat, raised value).
        /// #59000D itself is unreadable as text on a dark panel — use this for alarm states.
        /// </summary>
        public static readonly Color CorruptedBright = new(0.851f, 0f, 0.122f, 1f);

        // ─── Derived tints ────────────────────────────────────────────────────────

        public static readonly Color HealthyDim = new(0.851f, 0.922f, 1f, 0.62f);
        public static readonly Color HealthyFaint = new(0.851f, 0.922f, 1f, 0.32f);

        /// <summary>Near-black with a faint venous cast — panel fill.</summary>
        public static readonly Color PanelBackground = new(0.031f, 0.016f, 0.020f, 0.66f);

        /// <summary>Empty part of a progress/pressure bar.</summary>
        public static readonly Color BarBackground = new(0.098f, 0.016f, 0.031f, 1f);

        // ─── Helpers ──────────────────────────────────────────────────────────────

        /// <summary>Blends Healthy → CorruptedBright. Use for "getting worse" gradients.</summary>
        public static Color Decay(float t) => Color.Lerp(Healthy, CorruptedBright, Mathf.Clamp01(t));

        /// <summary>Alpha pulse on unscaled time — for alarm states that must not sit still.</summary>
        public static Color Pulse(Color color, float speed = 2.6f, float minAlpha = 0.5f)
        {
            float t = (Mathf.Sin(Time.unscaledTime * speed) + 1f) * 0.5f;
            color.a *= Mathf.Lerp(minAlpha, 1f, t);
            return color;
        }
    }
}