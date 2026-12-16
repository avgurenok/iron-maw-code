using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Top-center line of the spectate mode: the watched contributor's name between the A/D switch keys, in a dim ink so
    /// it stays out of the way. Built by GhostSpectator for the local owner while it watches.
    /// </summary>
    public class GhostSpectateCaption : ContributorNotice
    {
        private static readonly Vector2 TopMargin = new(0f, 5f);

        protected override Vector2 ScreenAnchor => new(0.5f, 1f);
        protected override Vector2 EdgeMargin => TopMargin;
    }
}
