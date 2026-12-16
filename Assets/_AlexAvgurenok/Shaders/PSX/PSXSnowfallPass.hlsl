#ifndef IRONMAW_PSX_SNOWFALL_PASS_INCLUDED
#define IRONMAW_PSX_SNOWFALL_PASS_INCLUDED

// PSX Snowfall: the snow field drawn by PSXSnowfall (C#) as one static mesh of quads. Every corner of a
// quad carries the same random seed in [0,1)^3; the vertex shader moves the flake by the CPU-integrated
// drift, wraps it into a box around the CURRENT camera (world-anchored, endless) and builds a
// camera-facing quad in clip space. Nothing is simulated per particle on the CPU.
//
// Why billboards and not free-rotating two-sided cards: at 360p an edge-on card is a 1 px sliver that
// shimmers like noise, and the flake shape is the whole read. The tumble is the frame swap instead.
//
// Cutout, not blended: flakes write depth, so the depth fog covers far flakes like any other geometry,
// and there is nothing to sort. The fade toward the box edge is screen-door dither.
// Flakes inside train interiors (InteriorLightVolumes boxes) or station halls (_SnowShelters) collapse.

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
#include "PSXCommon.hlsl"
#include "Assets/_AlexAvgurenok/Shaders/Lighting/InteriorLightVolumes.hlsl"
#include "Assets/_AlexAvgurenok/Shaders/Lighting/SunShelters.hlsl"
#if defined(SNOW_FORWARD_PASS)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DistanceFog.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "PSXLights.hlsl"
#elif defined(SNOW_DEPTH_NORMALS_PASS)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PackNormalsTexture.hlsl"
#endif

#define SNOW_MAX_SHELTERS 4
// Extra meters around every SunShelter box inside which flakes vanish (hull walls are >= 0.4 m thick).
#define SNOW_SHELTER_MARGIN 0.25

CBUFFER_START(UnityPerMaterial)
    float4 _BaseMap_TexelSize;
    float4 _BaseMap2_TexelSize;
    half4  _BaseColor;
    half   _Cutoff;
    half   _LightClamp;
    half   _MinPixels;
    half   _SolidBelowPixels;
    half   _FadeStart;
    half   _SnapStrength;
    half   _TextureColorBits;
CBUFFER_END

// Per frame from PSXSnowfall (MaterialPropertyBlock).
float4 _SnowDrift;      // xyz = drift, m; w = frame clock
float4 _SnowField;      // x = box edge, m; y = flake size, m; z = flutter, m; w = speed variance
float4x4 _SnowShelters[SNOW_MAX_SHELTERS];
float _SnowShelterCount;

TEXTURE2D(_BaseMap);    SAMPLER(sampler_BaseMap);
TEXTURE2D(_BaseMap2);

struct Attributes
{
    float3 seed   : POSITION;
    float4 corner : TEXCOORD0; // xy = quad corner 0/1; z = speed random; w = frame random
    float2 extra  : TEXCOORD1; // x = flutter random; y = 1 mirrors the sprite
};

struct Varyings
{
    float4 positionCS : SV_POSITION;
    float2 uv         : TEXCOORD0;
    // x = frame (0/1); y = solid (tiny flakes ignore texture alpha); z = edge fade (dither threshold)
    half3  flake      : TEXCOORD1;
#if defined(SNOW_FORWARD_PASS)
    half4  color      : TEXCOORD2; // rgb = color x light; a = fog-free fraction
#endif
};

bool SnowInsideBox(float4x4 worldToBox, float3 positionWS)
{
    float3 p = mul(worldToBox, float4(positionWS, 1.0)).xyz;
    return all(abs(p) <= 1.0);
}

bool SnowSheltered(float3 positionWS)
{
    bool sheltered = false;
    // Confined light count 0 = no train uploaded its boxes (the matrices may be stale or zero).
    UNITY_BRANCH
    if (_IM_ConfinedLightCount > 0.5)
    {
        [unroll] for (uint v = 0; v < IM_MAX_LIGHT_VOLUMES; ++v)
            sheltered = sheltered || SnowInsideBox(_IM_LightVolumes[v], positionWS);
    }
    // Every train SunShelter box (rooms + furnace maw recess, not covered by the light volumes) plus a safety margin.
    uint sunCount = (uint)min(_IM_SunShelterCount, (float)IM_MAX_SUN_SHELTERS);
    [loop] for (uint s = 0; s < sunCount; ++s)
    {
        float3 q = mul(_IM_SunShelters[s], float4(positionWS, 1.0)).xyz;
        float3 pastFace = (abs(q) - 1.0) * _IM_SunShelterParams[s].xyz; // meters past each face (<= 0 inside)
        sheltered = sheltered || all(pastFace <= SNOW_SHELTER_MARGIN);
    }
    uint count = (uint)min(_SnowShelterCount, (float)SNOW_MAX_SHELTERS);
    [loop] for (uint i = 0; i < count; ++i)
        sheltered = sheltered || SnowInsideBox(_SnowShelters[i], positionWS);
    return sheltered;
}

static const half SnowBayer[16] = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };

// Bayer 4x4 in (0, 1).
half SnowBayer4(float2 pixel)
{
    uint2 p = (uint2)pixel & 3u;
    return (SnowBayer[p.x + p.y * 4u] + 0.5) / 16.0;
}

Varyings PSXSnowfallVertex(Attributes input)
{
    Varyings output = (Varyings)0;

    float box = _SnowField.x;
    float speed = 1.0 + _SnowField.w * (input.corner.z * 2.0 - 1.0);
    float3 p = input.seed * box + _SnowDrift.xyz * speed;

    // Flutter: each flake sways on its own slow Lissajous path.
    float t = _TimeParameters.x;
    float frequency = lerp(1.8, 4.5, input.extra.x);
    float phase = input.extra.x * 43.0;
    p.x += sin(t * frequency + phase) * _SnowField.z;
    p.z += cos(t * frequency * 0.83 + phase * 1.7) * _SnowField.z;

    float3 local = (frac((p - _WorldSpaceCameraPos) / box) - 0.5) * box;
    float3 positionWS = _WorldSpaceCameraPos + local;
    float4 centerCS = TransformWorldToHClip(positionWS);

    // Collapsed flakes land outside the clip volume and are discarded.
    if (centerCS.w <= _ProjectionParams.y || SnowSheltered(positionWS))
    {
        output.positionCS = float4(-2.0, -2.0, -2.0, 1.0);
        return output;
    }

    float frame = fmod(floor(_SnowDrift.w * lerp(0.6, 1.4, input.corner.w) + input.corner.w * 13.0), 2.0);
    float2 texels = frame < 0.5 ? _BaseMap_TexelSize.zw : _BaseMap2_TexelSize.zw;
    float2 aspect = texels / max(texels.x, texels.y);

    // World size of one screen pixel at this depth; far flakes stay at least _MinPixels wide.
    float pixelWS = 2.0 * centerCS.w / (abs(UNITY_MATRIX_P._m11) * _ScreenParams.y);
    float size = max(_SnowField.y, _MinPixels * pixelWS);
    float pixels = size / pixelWS;

    float2 corner = input.corner.xy - 0.5;
    centerCS = PSXSnapClipPositionStrength(centerCS, _SnapStrength);
    centerCS.xy += corner * aspect * size * float2(UNITY_MATRIX_P._m00, UNITY_MATRIX_P._m11);
    output.positionCS = centerCS;

    output.uv = float2(input.extra.y > 0.5 ? 1.0 - input.corner.x : input.corner.x, input.corner.y);

    float distance = length(local);
    float halfBox = 0.5 * box;
    float fadeStart = halfBox * _FadeStart;
    half solid = saturate((_SolidBelowPixels - pixels) / max(_SolidBelowPixels * 0.5, 0.01));
    half fade = 1.0 - saturate((distance - fadeStart) / max(halfBox - fadeStart, 0.01));
    output.flake = half3(frame, solid, fade);

#if defined(SNOW_FORWARD_PASS)
    // A flake is not a surface: lit like a cloud, attenuation only (see PSX Lit Particles, Directionality 0).
    float3 light = EvaluateAmbientProbeSRGB(half3(0.0, 0.0, 0.0));
    Light mainLight = GetMainLight();
    light += mainLight.color * mainLight.distanceAttenuation;
    #if defined(_ADDITIONAL_LIGHTS) || defined(_ADDITIONAL_LIGHTS_VERTEX)
    uint lightCount = PSX_ALL_LIGHTS_COUNT;
    [loop] for (uint i = 0; i < lightCount; ++i)
    {
        PSXLight additional = PSXGetAdditionalLight(PSX_ALL_LIGHTS_INDEX(i), positionWS);
        light += additional.color * additional.attenuation;
    }
    #endif

    half fog = 1.0;
    if (DistanceFogAvailable() && IsFogEnabled())
        fog = DistanceFogOcclusionFactor(max(centerCS.w - _ProjectionParams.y, 0.0));
    output.color = half4(_BaseColor.rgb * min(light, _LightClamp), fog);
#endif

    return output;
}

half4 SnowTexel(Varyings input)
{
    half4 first = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv);
    half4 second = SAMPLE_TEXTURE2D(_BaseMap2, sampler_BaseMap, input.uv);
    half4 texel = input.flake.x < 0.5 ? first : second;
    texel.a = max(texel.a, input.flake.y);
    clip(texel.a - _Cutoff);
    clip(input.flake.z - SnowBayer4(input.positionCS.xy));
    return texel;
}

#if defined(SNOW_FORWARD_PASS)
half4 PSXSnowfallFragment(Varyings input) : SV_Target
{
    half4 texel = SnowTexel(input);
    half3 rgb = PSXQuantizeColor(texel.rgb, _TextureColorBits) * input.color.rgb;
    rgb = lerp(half3(unity_FogColor.rgb), rgb, input.color.a);
    // Alpha 0.125 = "no ink" marker for Ink Edges (flakes write depth but must not be outlined).
    return half4(PSXClipToLdr(ClampExposed(GetPreExposureMultiplier() * rgb)), 0.125);
}
#else
half4 PSXSnowfallDepthFragment(Varyings input) : SV_Target
{
    SnowTexel(input);
    #if defined(SNOW_DEPTH_NORMALS_PASS)
    // Flakes face the camera: the world normal points back along the view.
    return half4(PackNormalWSToTexture(NormalizeNormalPerPixel(-GetViewForwardDir())), 0.0);
    #else
    return input.positionCS.z;
    #endif
}
#endif

#endif
