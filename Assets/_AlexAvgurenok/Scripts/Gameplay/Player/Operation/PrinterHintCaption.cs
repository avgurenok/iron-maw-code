using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Top-center line with the one-time nudge toward the cab printer. Its own line (below the day banner), so no other
    /// notice covers it. Built by PlayerInteractor for the local owner; shown by PaperPrinter.
    /// </summary>
    public class PrinterHintCaption : ContributorNotice
    {
        /// <summary>How long the hint stays up (s).</summary>
        public const float HoldSeconds = 6f;

        /// <summary>Warm yellow, the same family as the '!' over the printer.</summary>
        public static readonly Color Ink = new(0.78f, 0.62f, 0.24f, 1f);

        private static readonly Vector2 TopMargin = new(0f, 100f);

        protected override Vector2 ScreenAnchor => new(0.5f, 1f);
        protected override Vector2 EdgeMargin => TopMargin;
    }
}
