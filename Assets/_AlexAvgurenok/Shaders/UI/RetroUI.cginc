// Retro look for Screen Space - Overlay UI (menus, pause, loading), done per draw instead of in a low-res RT:
// overlay canvases have no camera to post-process, and an RT canvas would break raycasts.
//  1. Vertex snap: quad corners move outward onto a screen-locked grid of `cell` target pixels.
//  2. Cell sampling: every target pixel in a cell samples the texture at the cell center (point look).
//  3. Ordered dither: sRGB color and alpha quantized against a Bayer4 threshold per dither cell.
// The grid lives in "pixel space" = clip xy mapped to [0, target size], y up. Vertex snap and fragment grid
// both use it, so they agree whatever the API's y flip; SV_POSITION is never used for the grid.
#ifndef IRONMAW_RETRO_UI_INCLUDED
#define IRONMAW_RETRO_UI_INCLUDED

// Set by RetroUIGlobals: xy = target size in pixels, z = target pixels per RetroGrid pixel (1080p -> 4).
// z <= 0 (edit mode, nobody pushed yet): everything here is a pass-through.
float4 _RetroUIScreen;

inline bool RetroUIEnabled() { return _RetroUIScreen.z > 0.0; }

// Integer cells: fractional ones give 1/2-pixel-wide strokes side by side, which reads as a rendering bug.
inline float RetroCell(float scale) { return max(1.0, round(_RetroUIScreen.z * scale)); }

inline float2 RetroClipToPixel(float4 clip) { return (clip.xy / clip.w * 0.5 + 0.5) * _RetroUIScreen.xy; }

// uGUI and TMP emit quads as BL, TL, TR, BR (4 vertices each, batches keep the alignment). Minimum corners floor,
// maximum corners ceil, so a 1-unit ink rule grows to one cell instead of collapsing to zero.
float4 RetroSnapVertex(float4 clip, uint vertexId, float cell)
{
    if (!RetroUIEnabled()) return clip;

    uint corner = vertexId & 3u;
    float2 localMax = float2(corner >= 2u ? 1.0 : 0.0, (corner == 1u || corner == 2u) ? 1.0 : 0.0);
    // Local +x/+y can point either way in pixel space (projection flip): compare against the matrix axes.
    float2 axisSign = float2(UNITY_MATRIX_MVP[0][0], UNITY_MATRIX_MVP[1][1]);
    float2 growsUp = (axisSign >= 0.0) ? localMax : 1.0 - localMax;

    float2 p = RetroClipToPixel(clip) / cell;
    // Small bias: a corner already on a grid line must not jump a whole cell.
    float2 snapped = lerp(floor(p + 0.01), ceil(p - 0.01), growsUp) * cell;
    clip.xy = (snapped / _RetroUIScreen.xy * 2.0 - 1.0) * clip.w;
    return clip;
}

// Target-pixel steps (along ddx, ddy) that move pixel-space position p by delta. ddx(p) is (+-1, 0) on a plain
// overlay, but solving the 2x2 keeps it right for any flip.
float2 RetroScreenSteps(float2 p, float2 delta)
{
    float2 dx = ddx(p);
    float2 dy = ddy(p);
    float det = dx.x * dy.y - dy.x * dx.y;
    if (abs(det) < 1e-5) return 0.0;
    return float2(dy.y * delta.x - dy.x * delta.y, dx.x * delta.y - dx.y * delta.x) / det;
}

// UV at the center of p's cell, extrapolated along the UV derivatives. Sample it with tex2Dgrad and the
// ORIGINAL uv derivatives: this uv is constant per cell and its own derivatives spike at cell borders.
float2 RetroCellUV(float2 uv, float2 p, float cell)
{
    float2 center = (floor(p / cell) + 0.5) * cell;
    float2 steps = RetroScreenSteps(p, center - p);
    return uv + ddx(uv) * steps.x + ddy(uv) * steps.y;
}

// Arithmetic Bayer4 (same as DitherFullscreen), centered: mean threshold 0, range [-0.47, 0.47].
inline float RetroBayer2(float2 a)
{
    a = floor(a);
    return frac(a.x * 0.5 + a.y * a.y * 0.75);
}
inline float RetroThreshold(float2 p, float cell)
{
    float2 c = floor(p / cell);
    return RetroBayer2(0.5 * c) * 0.25 + RetroBayer2(c) + 1.0 / 32.0 - 0.5;
}

inline float RetroQuantize(float value, float levels, float threshold)
{
    float steps = max(levels - 1.0, 1.0);
    return saturate(round(value * steps + threshold) / steps);
}

// Straight (not premultiplied) linear color in, same out. Quantized in sRGB like the gameplay dither.
// darkKnee: below this sRGB luma the color threshold fades out, so near-black rounds down to clean black
// instead of sprouting grey dots (the backdrops are (8,7,7)). Alpha keeps the full threshold: the dim slips
// are black with alpha.
half4 RetroDither(half4 color, float2 p, float cell, float colorLevels, float alphaLevels, float darkKnee)
{
    if (!RetroUIEnabled()) return color;

    float t = RetroThreshold(p, cell);
    float3 srgb = saturate(color.rgb);
#if !defined(UNITY_COLORSPACE_GAMMA)
    srgb = LinearToGammaSpace(srgb);
#endif
    float luma = dot(srgb, float3(0.299, 0.587, 0.114));
    float tc = t * saturate(luma / max(darkKnee, 1e-3));
    srgb = float3(RetroQuantize(srgb.r, colorLevels, tc), RetroQuantize(srgb.g, colorLevels, tc),
                  RetroQuantize(srgb.b, colorLevels, tc));
#if !defined(UNITY_COLORSPACE_GAMMA)
    srgb = GammaToLinearSpace(srgb);
#endif
    color.rgb = srgb;
    color.a = RetroQuantize(color.a, alphaLevels, t);
    return color;
}

#endif
