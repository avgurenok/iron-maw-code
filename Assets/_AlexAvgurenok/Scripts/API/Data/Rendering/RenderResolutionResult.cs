using UnityEngine;

namespace Avgurenok.API
{
    public readonly struct RenderResolutionResult
    {
        public readonly bool UseRenderTexture;
        public readonly Vector2Int RenderSize;  // RenderTexture size
        public readonly Vector2Int PresentSize; // On-screen RawImage size (may be smaller than the screen)
        public readonly string Reason;          // Why this decision was made, for logs/debugging

        private RenderResolutionResult(bool useRT, Vector2Int render, Vector2Int present, string reason)
        {
            UseRenderTexture = useRT;
            RenderSize = render;
            PresentSize = present;
            Reason = reason;
        }

        public static RenderResolutionResult Native(Vector2Int screen, string reason)
            => new(false, screen, screen, reason);

        public static RenderResolutionResult Scaled(Vector2Int render, Vector2Int present, string reason)
            => new(true, render, present, reason);
    }
}