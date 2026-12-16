using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Bottom-right corner block with what the keys do for the item in the local player's hand ("LMB  TOGGLE" / "G  DROP").
    /// Same look as ContributorNotice, its own line. Built by PlayerInteractor for the local owner.
    /// </summary>
    public class HeldItemHintCaption : ContributorNotice
    {
        private static readonly Vector2 CornerMargin = new(5f, 5f);

        private IRuntimeRegistry _registry;
        private HeldItemController _controller;

        protected override Vector2 ScreenAnchor => new(1f, 0f);
        protected override Vector2 EdgeMargin => CornerMargin;

        protected override void Update()
        {
            if (_registry == null) ServiceLocator.TryResolve(out _registry);
            if (_controller == null) _registry?.TryGetFirst(out _controller);

            HeldItemBase hand = _controller != null ? _controller.HandItem : null;
            if (hand != null && hand.IsUsableNow)
            {
                // A ghost's hand only throws, except paper, which it may still read and stick.
                string text = PlayerGhost.LocalIsGhost && hand is not IGhostUsableItem ? ControlHints.GhostThrow : hand.ControlsHint;
                if (!string.IsNullOrEmpty(text)) Show(TranslateLines(text));
            }

            base.Update();
        }
    }
}
