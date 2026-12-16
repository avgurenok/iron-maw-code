#ifndef IRONMAW_INTERIOR_LIGHT_VOLUMES_INCLUDED
#define IRONMAW_INTERIOR_LIGHT_VOLUMES_INCLUDED

// Interior volumes: train lamps do not light past the train walls, without using shadows.
//
// Interior lamps are shadowless (shadows are the main frame cost), so their light would leak
// through the hull onto the ground and fog. Instead each such lamp has a mask of allowed boxes
// (Belly, corridor, cab); outside all its boxes its contribution is zero. Boxes and lamps are
// uploaded every frame by InteriorLightVolumes (C#).
//
// Lamps are identified by position: URP passes nothing we could tag without extra variants, and a
// 5 cm match is reliable since lamps are at least 1 m apart. Unlisted lights (headlight,
// flashlights, gas lantern) are untouched.
//
// A box matrix maps world space into the box's normalized space: inside means |p| <= 1 on all axes.
// Cost: up to 8 position compares per light, plus one matrix multiply per box for a confined lamp.

#define IM_MAX_LIGHT_VOLUMES 8
#define IM_MAX_CONFINED_LIGHTS 8

float4x4 _IM_LightVolumes[IM_MAX_LIGHT_VOLUMES];
float4 _IM_ConfinedLights[IM_MAX_CONFINED_LIGHTS]; // xyz = world position, w = box bitmask
float _IM_ConfinedLightCount;

// One search of the confined-lamp table: true if the lamp is listed (first match), boxMask = its boxes.
// Light loops that need both the hull mask and "is confined" call this ONCE per light: every inlined
// copy of a loop inside the light loop adds ANGLE/D3D11 link time on Web (2026-12-10 bench: the double
// search cost ~10% of a lit PSX variant's ~0.6 s first-draw compile).
bool IMFindConfinedLight(float3 lightPositionWS, out uint boxMask)
{
    boxMask = 0u;
    bool found = false;
    uint count = (uint)min(_IM_ConfinedLightCount, (float)IM_MAX_CONFINED_LIGHTS);
    [loop] for (uint i = 0; i < count; ++i)
    {
        float3 d = _IM_ConfinedLights[i].xyz - lightPositionWS;
        if (dot(d, d) < 0.0025)
        {
            boxMask = (uint)_IM_ConfinedLights[i].w;
            found = true;
            break;
        }
    }
    return found;
}

// 1 = the point is inside one of the boxes in boxMask, 0 = outside all of them.
float IMInsideLightBoxes(uint boxMask, float3 positionWS)
{
    float inside = 0.0;
    [loop] for (uint v = 0; v < IM_MAX_LIGHT_VOLUMES; ++v)
    {
        if ((boxMask & (1u << v)) == 0u)
            continue;
        float3 p = mul(_IM_LightVolumes[v], float4(positionWS, 1.0)).xyz;
        if (all(abs(p) <= 1.0))
        {
            inside = 1.0;
            break;
        }
    }
    return inside;
}

// 1 = light reaches the point, 0 = point is outside all of this lamp's boxes.
float IMInteriorLightMask(float3 lightPositionWS, float3 positionWS)
{
    uint boxMask;
    float mask = 1.0;
    UNITY_BRANCH
    if (IMFindConfinedLight(lightPositionWS, boxMask))
        mask = IMInsideLightBoxes(boxMask, positionWS);
    return mask;
}

// Whether this is an interior lamp; its light is already in the lightmap of baked train renderers
// (TrainBakedLight.hlsl).
bool IMIsConfinedLight(float3 lightPositionWS)
{
    uint boxMask;
    return IMFindConfinedLight(lightPositionWS, boxMask);
}

// Constant fog inside the hull: inside these boxes (cabin boxes inset away from walls and doorways in C#)
// the fog color is multiplied by _IM_WarmFogTint.rgb = interior albedo / profile albedo and its density by
// _IM_WarmFogDensity, so the cabin fog looks the same under the street and the station profile.
// The weight fades over _IM_WarmFogTint.w normalized units at the box faces, so there is no hard seam.
float4x4 _IM_WarmFogBoxes[IM_MAX_LIGHT_VOLUMES];
float _IM_WarmFogCount;
float4 _IM_WarmFogTint;
float _IM_WarmFogDensity; // density ratio inside: interior density / active profile density

float _IM_FogDensityBoost; // extra fog density as a fraction (0 = none, 1 = x2); written by GlobalVolumeCompositor
float _IM_InteriorSunFog;// sun/ambient fog lighting kept inside the hull (0 = none, like the sunless station)

half IMInteriorFogWeight(float3 positionWS)
{
    uint count = (uint)min(_IM_WarmFogCount, (float)IM_MAX_LIGHT_VOLUMES);
    half w = 0;
    [loop] for (uint i = 0; i < count; ++i)
    {
        float3 p = abs(mul(_IM_WarmFogBoxes[i], float4(positionWS, 1.0)).xyz);
        w = max(w, saturate((1.0 - max(p.x, max(p.y, p.z))) / max(_IM_WarmFogTint.w, 1e-3)));
    }
    return w;
}

// Base (sun/ambient) fog color inside the hull; call before native lights are added.
half3 IMInteriorSunFog(float3 positionWS, half3 baseFog)
{
    return baseFog * lerp(1.0h, (half)_IM_InteriorSunFog, IMInteriorFogWeight(positionWS));
}

half4 IMWarmFog(float3 positionWS, half4 color)
{
    half w = IMInteriorFogWeight(positionWS);
    color.rgb *= lerp((half3)1.0, (half3)_IM_WarmFogTint.rgb, w);
    color.a *= lerp(1.0h, (half)_IM_WarmFogDensity, w);
    return color;
}

#endif
