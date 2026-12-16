using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Top-center line with the take-off hint after a hat purchase. Its own line, so no other notice or prompt covers it.
    /// Built by PlayerInteractor for the local owner; shown by PlayerHatWearer.
    /// </summary>
    public class HatHintCaption : ContributorNotice
    {
        private static readonly Vector2 TopMargin = new(0f, MenuKeyHintCaption.BottomEdge + 4f); // below the top-left key block

        protected override Vector2 ScreenAnchor => new(0.5f, 1f);
        protected override Vector2 EdgeMargin => TopMargin;
    }
}
