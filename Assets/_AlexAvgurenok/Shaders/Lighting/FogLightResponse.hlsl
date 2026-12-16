#ifndef IRONMAW_FOG_LIGHT_RESPONSE_INCLUDED
#define IRONMAW_FOG_LIGHT_RESPONSE_INCLUDED

// Per-light volumetric fog response (FogLightResponse.cs, "Volumetric Fog Light"). OPT-IN: the fog
// sees only listed lights; an unlisted light returns 0 and is skipped before sampling. Lights are
// matched by world position (5 cm), like InteriorLightVolumes. Count 0 = the VF2 patch skips the
// whole native-light walk. Used only by the VF2 Raymarch2D.cginc patch.

#define IM_MAX_FOG_LIGHTS 32

float4 _IM_FogLights[IM_MAX_FOG_LIGHTS]; // xyz = world position, w = fog intensity, negative = no fog shadows
float _IM_FogLightCount;

float IMFogLightResponse(float3 lightPositionWS)
{
    uint count = (uint)min(_IM_FogLightCount, (float)IM_MAX_FOG_LIGHTS);
    [loop] for (uint i = 0; i < count; ++i)
    {
        float3 d = _IM_FogLights[i].xyz - lightPositionWS;
        if (dot(d, d) < 0.0025)
            return _IM_FogLights[i].w;
    }
    return 0.0;
}

#endif
