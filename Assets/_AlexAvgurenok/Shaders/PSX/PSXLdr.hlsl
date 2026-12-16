#ifndef IRONMAW_PSX_LDR_INCLUDED
#define IRONMAW_PSX_LDR_INCLUDED

// The project renders LDR with no tonemapping (Web and PC). Per-channel clipping turns any value above 1
// white-yellow: an amber lamp (4, 3.1, 1.7) became (1, 1, 1), a red CRT phosphor lost its red. Instead scale
// the color down by its brightest channel (hue kept), then let real overshoot burn toward white a little,
// so a lamp core still reads hot and a 600x flash stays white. Values <= 1 pass through untouched.
// Requires Core.hlsl.
#define PSX_LDR_WHITE_BURN 0.1
half3 PSXClipToLdr(half3 color)
{
    // Branchless: an early return under UNITY_BRANCH made FXC/GLES warn "potentially uninitialized".
    half peak = max(color.r, max(color.g, color.b));
    half3 hue = color / max(peak, 1.0);
    half3 burned = lerp(hue, half3(1.0, 1.0, 1.0), saturate((peak - 1.0) * PSX_LDR_WHITE_BURN));
    return peak <= 1.0 ? color : burned;
}

#endif
