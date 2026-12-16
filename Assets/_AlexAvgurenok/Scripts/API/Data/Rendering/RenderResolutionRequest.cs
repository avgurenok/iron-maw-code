using UnityEngine;

namespace Avgurenok.API
{
    // All inputs for the calculation; a struct so it is allocation-free and easy to test.
    public readonly struct RenderResolutionRequest
    {
        public readonly Vector2Int ScreenSize;
        public readonly RenderResolutionMode Mode;
        public readonly int TargetHeight;
        public readonly int ExactWidth;
        public readonly bool IntegerScaleOnly;
        public readonly float MinAspect;
        public readonly float MaxAspect;
        public readonly int MaxRenderWidth;

        public RenderResolutionRequest(Vector2Int screenSize, RenderResolutionMode mode, int targetHeight,
            int exactWidth, bool integerScaleOnly, float minAspect, float maxAspect, int maxRenderWidth)
        {
            ScreenSize = screenSize;
            Mode = mode;
            TargetHeight = targetHeight;
            ExactWidth = exactWidth;
            IntegerScaleOnly = integerScaleOnly;
            MinAspect = minAspect;
            MaxAspect = maxAspect;
            MaxRenderWidth = maxRenderWidth;
        }
    }
}