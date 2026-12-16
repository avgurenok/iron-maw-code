#ifndef IRONMAW_PSX_COMMON_INCLUDED
#define IRONMAW_PSX_COMMON_INCLUDED

#include "Assets/_AlexAvgurenok/Shaders/PSX/PSXLdr.hlsl"

// Shared by all PSX shaders (PSX Lit, PSX Lit Particles): vertex snapping and color reduction.
// No UnityPerMaterial here: each shader has its own CBUFFER and passes material params explicitly.
// Requires Core.hlsl and Color.hlsl.

// Globals written by PSXRenderSettings (C#). Intentionally not per-material: one lever for the whole frame.
// y = virtual screen grid height for vertex snapping (like the PS1 GTE without subpixels). Width
//     comes from the CURRENT camera aspect (_ScreenParams), so it works for both game and Scene View;
//     x is unused;
// z = global jitter multiplier (0 = off);
// w = 1 if the component exists in the scene; at 0 the defaults below are used so materials still
//     look right without it (previews, MainMenu).
float4 _PSX_SnapParams;

// 160 on the 270p target = 1.69 px cells (max shift 0.84 px): visible stair-stepping, still sub-pixel cracks.
// 240 (PS1) = 1.125 px too subtle, 180 = 1.5 px still mild; 135 (2 px) opens T-junction and decal cracks. Shared vertices
// snap identically, so watertight meshes never split.
#define PSX_DEFAULT_SNAP_HEIGHT 160.0

// Snaps a vertex to the virtual screen grid in NDC. materialStrength is the material's _SnapStrength.
float4 PSXSnapClipPositionStrength(float4 positionCS, float materialStrength)
{
    bool configured = _PSX_SnapParams.w > 0.5;
    float strength = materialStrength * (configured ? _PSX_SnapParams.z : 1.0);

    // w <= 0 means behind the camera; dividing by w would flip it.
    if (strength <= 0.0 || positionCS.w <= 0.0)
        return positionCS;

    float height = configured ? _PSX_SnapParams.y : PSX_DEFAULT_SNAP_HEIGHT;
    float2 grid = float2(height * _ScreenParams.x / _ScreenParams.y, height);

    // strength < 1 makes the grid finer instead of blending with the original position, so vertices still snap.
    float2 halfGrid = max(grid * 0.5 / strength, 1.0);
    float2 ndc = positionCS.xy / positionCS.w;
    positionCS.xy = round(ndc * halfGrid) / halfGrid * positionCS.w;
    return positionCS;
}

// Texture color bit-depth reduction (5 bits ~ PS1 15-bit color). Quantized in gamma space: linear
// steps are too coarse in shadows, and the hardware quantized gamma values.
//
// Done in YCoCg rather than per RGB channel: luma is rounded, chroma rounds toward zero. Rounding
// R, G, B separately pushes near-gray pixels onto different levels and tints them green or pink;
// DXT1/BC1 565 storage makes compressed grays slightly tinted, so this is very common.
//
// Chroma is quantized as R-B and G-(R+B)/2 with step 1/levels (same step as one RGB channel).
// The dead zone is circular, on the chroma vector length: < 1 step becomes pure gray (565 tint on
// gray is up to 0.71 step), otherwise both axes round normally. Per-axis dead zones erased weak hues.
half3 PSXQuantizeColor(half3 color, half bits)
{
    UNITY_BRANCH
    if (bits > 0.0)
    {
        float levels = exp2(bits) - 1.0;
        float3 srgb = LinearToSRGB(saturate(color));

        float y = dot(srgb, float3(0.25, 0.5, 0.25));
        float2 chroma = float2(srgb.r - srgb.b, srgb.g - 0.5 * (srgb.r + srgb.b)) * levels;

        y = floor(y * levels + 0.5) / levels;
        chroma = (dot(chroma, chroma) < 1.0) ? 0.0 : round(chroma);
        float co = 0.5 * chroma.x / levels;
        float cg = 0.5 * chroma.y / levels;

        srgb = float3(y + co - cg, y + cg, y - co - cg);
        color = SRGBToLinear(saturate(srgb));
    }
    return color;
}

// Spherical far clip (SphericalFarClip.cs): cuts by distance to the camera, so turning the view never
// pops geometry the way the flat far plane does at screen edges. 0 = off for cameras without the component.
float _IronMaw_SphereClipRadius;
// Ordinary renderers dissolve from this distance out to the radius (screen-door dither, like the far tier) instead of
// being cut through. <= 0 or >= radius: hard edge.
float _IronMaw_SphereClipFadeStart;
// Far tier (renderers marked by SphericalFarClip.MarkFarTier, station facades): x = radius, y = radius where the
// screen-door fade starts. x = 0: no far tier, marked renderers clip like the rest.
float4 _IronMaw_SphereClipFar;
#define PSX_FAR_TIER_BIT 1u // SphericalFarClip.FarTierUserBit

// 4x4 Bayer ordered dither per cell: (0..15 + 0.5) / 16. Same pattern as the dither post effect; the cell is a
// texel (forward pass light dither, anchored to the object's texture) or a pixel (SV_POSITION.xy, far tier fade).
float PSXBayer4(float2 cell)
{
    int2 p = int2(frac(cell * 0.25) * 4.0 + 0.5) & 3;
    int xy = p.x ^ p.y;
    int v = ((xy & 1) << 3) | ((p.y & 1) << 2) | (((xy >> 1) & 1) << 1) | ((p.y >> 1) & 1);
    return (v + 0.5) / 16.0;
}

// pixel = SV_POSITION.xy of the fragment (both tiers dissolve with a screen-door dither near their radius).
void PSXSphereClipRelative(float3 positionRWS, float2 pixel)
{
    if (_IronMaw_SphereClipRadius <= 0.0) return;
    float distanceSq = dot(positionRWS, positionRWS);
    UNITY_BRANCH if ((unity_RendererUserValue & PSX_FAR_TIER_BIT) != 0u && _IronMaw_SphereClipFar.x > 0.0)
    {
        float fade = (_IronMaw_SphereClipFar.x - sqrt(distanceSq)) / max(_IronMaw_SphereClipFar.x - _IronMaw_SphereClipFar.y, 1e-3);
        clip(fade - PSXBayer4(pixel));
        return;
    }

    float radius = _IronMaw_SphereClipRadius;
    float start = _IronMaw_SphereClipFadeStart;
    UNITY_BRANCH if (start > 0.0 && start < radius && distanceSq > start * start)
        clip((radius - sqrt(distanceSq)) / (radius - start) - PSXBayer4(pixel));
    else
        clip(radius * radius - distanceSq);
}

void PSXSphereClip(float3 positionWS, float2 pixel)
{
    PSXSphereClipRelative(positionWS - _WorldSpaceCameraPos, pixel);
}

// Far down the route (|z| ~ 20+ km) a float world position has ~2 mm steps. View * absolute position
// cancels two huge numbers per vertex, and that error changes every frame as the camera moves: after the
// PSX vertex snap, close meshes (own body, held items) jump a pixel back and forth. Subtracting the camera
// first keeps the math in small numbers. Only for camera passes (in ShadowCaster V is the light's view).
float4 PSXWorldToHClipCameraRelative(float3 positionWS)
{
    float3 positionVS = mul((float3x3)GetWorldToViewMatrix(), positionWS - GetCameraPositionWS());
    return mul(GetViewToHClipMatrix(), float4(positionVS, 1.0));
}

#endif
