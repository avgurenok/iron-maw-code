#ifndef IRONMAW_SUN_SHELTERS_INCLUDED
#define IRONMAW_SUN_SHELTERS_INCLUDED

// Sun shelters: the main light (sun or moon) does not reach points inside roofed spaces, without shadows.
//
// The directional light casts no shadows (frame cost), so it would light everything inside the train or a
// building. Each shelter is a box; inside it the main light is zero, and it fades back in over
// `fade` meters outside the box, so an object thrown out through a door brightens within a step.
// Boxes come from SunShelter components (C#), uploaded every frame since they may move with the train.
//
// A box matrix maps world space into normalized box space (|p| <= 1 inside); params.xyz = half extents in
// meters, params.w = fade distance in meters. Cost: one matrix multiply per active box per pixel.

#define IM_MAX_SUN_SHELTERS 16

float4x4 _IM_SunShelters[IM_MAX_SUN_SHELTERS];
float4 _IM_SunShelterParams[IM_MAX_SUN_SHELTERS];
float _IM_SunShelterCount;

// Surfaces take the darker of two probes pushed this far from the exact pixel position:
//  - along the normal: interior faces on or past the box faces (wall seams, door jambs seen edge-on)
//    point into the room;
//  - toward the camera: hull exterior faces glimpsed through snapping cracks from inside.
// From outside both probes move out, so the hull stays sunlit.
#define IM_SUN_SHELTER_PROBE_OFFSET 0.3

// 1 = sun reaches the point, 0 = point is inside a shelter.
half IMSunShelterMask(float3 positionWS)
{
    uint count = (uint)min(_IM_SunShelterCount, (float)IM_MAX_SUN_SHELTERS);
    half mask = 1.0;
    [loop] for (uint i = 0; i < count; ++i)
    {
        float3 p = mul(_IM_SunShelters[i], float4(positionWS, 1.0)).xyz;
        float4 prm = _IM_SunShelterParams[i];
        float3 outside = max(abs(p) - 1.0, 0.0) * prm.xyz; // meters past each face
        mask = min(mask, (half)saturate(length(outside) / max(prm.w, 1e-3)));
    }
    return mask;
}

// Surface variant (see IM_SUN_SHELTER_PROBE_OFFSET). Pass the exact interpolated position, not the
// light-texel snapped one: at grazing angles the snap extrapolates meters past the room box.
half IMSunShelterMaskSurface(float3 positionWS, half3 normalWS, half3 viewDirWS)
{
    // Single exit: an early return inside a [branch] trips FXC's "potentially uninitialized" warning.
    half mask = 1.0;
    UNITY_BRANCH
    if (_IM_SunShelterCount >= 0.5)
        mask = min(IMSunShelterMask(positionWS + normalWS * IM_SUN_SHELTER_PROBE_OFFSET),
                   IMSunShelterMask(positionWS + viewDirWS * IM_SUN_SHELTER_PROBE_OFFSET));
    return mask;
}

#endif
