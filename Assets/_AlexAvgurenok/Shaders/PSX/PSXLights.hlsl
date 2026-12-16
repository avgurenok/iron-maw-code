#ifndef IRONMAW_PSX_LIGHTS_INCLUDED
#define IRONMAW_PSX_LIGHTS_INCLUDED

// Additional lights without shadows or cookies, for per-vertex lighting (PSX Lit, PSX Lit Particles).
// Requires Lighting.hlsl and InteriorLightVolumes.hlsl already included: PSX Lit overrides
// SAMPLE_TEXTURE2D_SHADOW before Lighting.hlsl, so include order is left to the shader.

struct PSXLight
{
    // float, not half as in URP Light: on Metal half is a true 16-bit with max 65504, while the
    // locomotive headlight intensity is 202500. That becomes INF, INF * 0 = NaN, and bloom spreads black squares.
    float3 color;
    half3 direction;
    float attenuation; // distance * spot cone
};

// Like URP GetAdditionalPerObjectLight but without shadow and cookie sampling: the vertex does not
// need them, and the pixel computes them separately as a mask.
// Without the interior hull mask: for loops that also need IMFindConfinedLight (one table search per
// light, then IMInsideLightBoxes), see PSXLitForwardPass.hlsl.
PSXLight PSXGetAdditionalLightUnmasked(uint lightIndex, float3 positionWS)
{
    float4 lightPositionWS = _AdditionalLightsPosition[lightIndex];
    half4 distanceAndSpotAttenuation = _AdditionalLightsAttenuation[lightIndex];
    half4 spotDirection = _AdditionalLightsSpotDir[lightIndex];

    // Directional lights have w = 0 and direction in xyz; one formula for all types.
    float3 lightVector = lightPositionWS.xyz - positionWS * lightPositionWS.w;
    float distanceSqr = max(dot(lightVector, lightVector), HALF_MIN);

    PSXLight light;
    light.direction = half3(lightVector * rsqrt(distanceSqr));
    light.attenuation = DistanceAttenuation(distanceSqr, distanceAndSpotAttenuation.xy)
                      * AngleAttenuation(spotDirection.xyz, light.direction, distanceAndSpotAttenuation.zw);
    light.color = _AdditionalLightsColor[lightIndex].rgb;
    return light;
}

PSXLight PSXGetAdditionalLight(uint lightIndex, float3 positionWS)
{
    PSXLight light = PSXGetAdditionalLightUnmasked(lightIndex, positionWS);
    // Interior lamps stay inside the hull.
    light.attenuation *= IMInteriorLightMask(_AdditionalLightsPosition[lightIndex].xyz, positionWS);
    return light;
}

// Loops over ALL visible additional lights. Forward+ clusters cannot be used per vertex: the tile
// comes from the vertex screen position, and large polygons have vertices off-screen or behind the
// camera, so light would drop out per triangle. Brute force is cheap: few vertices, few lights.
#if USE_CLUSTER_LIGHT_LOOP
    // Forward+ buffer: extra directional lights first, then local ones (_FPParams0.z = their count).
    #define PSX_ALL_LIGHTS_COUNT min(URP_FP_DIRECTIONAL_LIGHTS_COUNT + URP_FP_PROBES_BEGIN, (uint)MAX_VISIBLE_LIGHTS)
    #define PSX_ALL_LIGHTS_INDEX(i) (i)
#else
    #define PSX_ALL_LIGHTS_COUNT ((uint)GetAdditionalLightsCount())
    #define PSX_ALL_LIGHTS_INDEX(i) ((uint)GetPerObjectLightIndex(i))
#endif

#endif
