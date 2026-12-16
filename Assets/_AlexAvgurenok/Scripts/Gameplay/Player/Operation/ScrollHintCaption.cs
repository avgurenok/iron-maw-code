using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// One-time top-center line after the intro manual is read: the mouse wheel switches inventory items.
    /// Its own line, so no other notice covers it. Built by PlayerInteractor for the local owner; fired by PaperSheet.
    /// </summary>
    public class ScrollHintCaption : ContributorNotice
    {
        private const float HintSeconds = 15f;
        private const string HintText = "SCROLL THE WHEEL OR PRESS Z / X TO\nSWITCH ITEMS IN YOUR INVENTORY";
        // Below the top-left MenuKeyHintCaption block, which it would otherwise overlap on a 480 px wide canvas.
        private static readonly Vector2 TopMargin = new(0f, MenuKeyHintCaption.BottomEdge + 4f);
        private static readonly Color HintInk = new(0.76f, 0.45f, 0.2f);

        private bool _shown;

        protected override Vector2 ScreenAnchor => new(0.5f, 1f);
        protected override Vector2 EdgeMargin => TopMargin;

        /// <summary>Shows the hint the first time only (per local player spawn, so once per run).</summary>
        public void ShowOnce()
        {
            if (_shown) return;
            _shown = true;
            HideLine<HatHintCaption>(); // same screen spot: the newer hint replaces the older one
            ShowAlarm(TranslateLines(HintText), HintInk, HintSeconds);
        }
    }
}
