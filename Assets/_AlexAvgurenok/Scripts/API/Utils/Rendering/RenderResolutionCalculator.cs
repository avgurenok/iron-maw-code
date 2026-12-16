using UnityEngine;

namespace Avgurenok.API
{
    public static class RenderResolutionCalculator
    {
        public const int MinRenderSide = 64;
        public const float FallbackAspect = 16f / 9f;
        private const float AspectMatchEpsilon = 0.01f;
        // An integer scale covering less than this share of screen height reads as broken, not pixel-perfect; fall back to fractional fit.
        private const float MinIntegerScaleCoverage = 0.8f;

        public static RenderResolutionResult Evaluate(in RenderResolutionRequest request)
        {
            Vector2Int screen = request.ScreenSize;

            // Minimized window / invalid screen: the caller should do nothing.
            if (screen.x <= 1 || screen.y <= 1)
                return RenderResolutionResult.Native(screen, "Invalid screen size (window minimized?)");

            if (request.Mode == RenderResolutionMode.Native)
                return RenderResolutionResult.Native(screen, "Native mode requested");

            if (request.TargetHeight < MinRenderSide)
                return RenderResolutionResult.Native(screen, $"Target height {request.TargetHeight} below {MinRenderSide}");

            // Downscale only: upscaling is pointless and harmful.
            if (screen.y <= request.TargetHeight)
                return RenderResolutionResult.Native(screen, "Screen height is already at or below target");

            Vector2Int renderSize = CalculateRenderSize(in request, screen);
            Vector2Int presentSize = CalculatePresentSize(screen, renderSize, request.IntegerScaleOnly);
            return RenderResolutionResult.Scaled(renderSize, presentSize, $"{request.Mode} @ {request.TargetHeight}p");
        }

        private static Vector2Int CalculateRenderSize(in RenderResolutionRequest request, Vector2Int screen)
        {
            float aspect = SafeAspect(screen);
            float clampedAspect = Mathf.Clamp(aspect, request.MinAspect, request.MaxAspect);

            int height = MakeEven(request.TargetHeight);
            int width = request.Mode == RenderResolutionMode.FixedExact
                ? MakeEven(request.ExactWidth)
                : MakeEven(Mathf.RoundToInt(height * clampedAspect));

            int hardLimit = Mathf.Max(MinRenderSide, Mathf.Min(request.MaxRenderWidth, SystemInfo.maxTextureSize));
            width = Mathf.Clamp(width, MinRenderSide, hardLimit);
            height = Mathf.Clamp(height, MinRenderSide, hardLimit);
            return new Vector2Int(width, height);
        }

        // Fit render into the screen: stretch fully when aspects match, otherwise letterbox/pillarbox.
        public static Vector2Int CalculatePresentSize(Vector2Int screen, Vector2Int render, bool integerScaleOnly)
        {
            if (integerScaleOnly)
            {
                float rawScale = Mathf.Min((float)screen.x / render.x, (float)screen.y / render.y);
                int scale = Mathf.Max(1, Mathf.FloorToInt(rawScale));
                var integerSize = new Vector2Int(render.x * scale, render.y * scale);

                if ((float)integerSize.y / screen.y >= MinIntegerScaleCoverage)
                    return integerSize;
            }

            float screenAspect = SafeAspect(screen);
            float renderAspect = SafeAspect(render);
            if (Mathf.Abs(screenAspect - renderAspect) <= AspectMatchEpsilon)
                return screen;

            float fit = Mathf.Min((float)screen.x / render.x, (float)screen.y / render.y);
            return new Vector2Int(
                Mathf.Max(1, Mathf.RoundToInt(render.x * fit)),
                Mathf.Max(1, Mathf.RoundToInt(render.y * fit)));
        }

        private static float SafeAspect(Vector2Int size)
        {
            if (size.y <= 0) return FallbackAspect;
            float aspect = (float)size.x / size.y;
            return float.IsNaN(aspect) || float.IsInfinity(aspect) || aspect <= 0f ? FallbackAspect : aspect;
        }

        private static int MakeEven(int value) => (value & 1) == 0 ? value : value + 1;
    }
}