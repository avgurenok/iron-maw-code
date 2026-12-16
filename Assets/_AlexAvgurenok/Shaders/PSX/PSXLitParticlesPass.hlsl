#ifndef IRONMAW_PSX_LIT_PARTICLES_PASS_INCLUDED
#define IRONMAW_PSX_LIT_PARTICLES_PASS_INCLUDED

// PSX Lit Particles: one transparent pass for ALL particles. Particles overdraw heavily, so the
// pixel is one texture sample and a few multiplies:
//   * all lighting (ambient, main, additional) is per VERTEX, 4 per quad. No shadows or cookies:
//     invisible on smoke/snow/sparks, and shadow atlas sampling per overdraw layer is the most
//     expensive thing a particle could do;
//   * fog and camera fade are per vertex too;
//   * per pixel: Base Map x vertex color, clip, optional soft particles (+1 depth sample).
// Glowing particles (sparks, embers, fire) use Unlit: Base Map x Color x particle color, no lighting.
// Color is HDR so sparks can exceed 1 and read in the dark.
//
// Kept from PSX Lit only what shows on particles: vertex snapping and texture color reduction.
// Affine UVs, light steps, dither and texel snap are dropped: invisible on camera-facing quads, but per-pixel cost.

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
// Fog and exposure (Lighting.hlsl includes these in the lit variant).
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DistanceFog.hlsl"
#include "PSXCommon.hlsl"
#if !defined(_PSX_UNLIT)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "Assets/_AlexAvgurenok/Shaders/Lighting/InteriorLightVolumes.hlsl"
    #include "Assets/_AlexAvgurenok/Shaders/Lighting/SunShelters.hlsl"
    #include "PSXLights.hlsl"
#endif
#if defined(_SOFTPARTICLES_ON)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
#endif

CBUFFER_START(UnityPerMaterial)
    float4 _BaseMap_ST;
    half4  _BaseColor;
    half   _Cutoff;
    half   _LightDirectionality;
    half   _LightClamp;
    half   _SoftParticlesDistance;
    half   _CameraFadeNear;
    half   _CameraFadeFar;
    half   _SnapStrength;
    half   _TextureColorBits;
    half   _FogSplitCutoff;
CBUFFER_END

TEXTURE2D(_BaseMap);    SAMPLER(sampler_BaseMap);

struct Attributes
{
    float4 positionOS : POSITION;
#if !defined(_PSX_UNLIT)
    float3 normalOS   : NORMAL;
#endif
    half4  color      : COLOR;
    float2 texcoord   : TEXCOORD0;
};

struct Varyings
{
    float4 positionCS : SV_POSITION;
    float2 uv         : TEXCOORD0;
    // rgb = Color x particle color x light; a = alpha x camera fade.
    half4  color      : TEXCOORD1;
    // x = fog-free fraction (1 = no fog); y = particle eye depth (soft particles).
    float2 fogAndEyeDepth : TEXCOORD2;
    float3 positionWS : TEXCOORD3;
};

#if !defined(_PSX_UNLIT)
// A particle quad is not a surface: with true Lambert, camera-facing smoke would be black when lit
// from behind the player. Directionality 0 = lit like a cloud (attenuation only), 1 = half-Lambert
// on the quad normal (flat particles, debris, meshes).
half PSXParticleDiffuse(half3 normalWS, half3 lightDirection)
{
    half halfLambert = saturate(dot(normalWS, lightDirection) * 0.5 + 0.5);
    return lerp(1.0, halfLambert, _LightDirectionality);
}

float3 PSXParticleVertexLight(float3 positionWS, half3 normalWS)
{
    // Normal x Directionality: at 0 SH returns the average ambient from all sides.
    float3 light = EvaluateAmbientProbeSRGB(normalWS * _LightDirectionality);

    Light mainLight = GetMainLight();
    light += mainLight.color * (mainLight.distanceAttenuation * IMSunShelterMask(positionWS) * PSXParticleDiffuse(normalWS, mainLight.direction));

    #if defined(_ADDITIONAL_LIGHTS) || defined(_ADDITIONAL_LIGHTS_VERTEX)
    uint lightCount = PSX_ALL_LIGHTS_COUNT;
    [loop] for (uint i = 0; i < lightCount; ++i)
    {
        PSXLight additional = PSXGetAdditionalLight(PSX_ALL_LIGHTS_INDEX(i), positionWS);
        light += additional.color * (additional.attenuation * PSXParticleDiffuse(normalWS, additional.direction));
    }
    #endif

    // PS1-style saturation, like PSX Lit Vertex Light Saturation: otherwise a particle near the
    // headlight (intensity 202500) goes HDR white, and INF in the half vertex color.
    return min(light, _LightClamp);
}
#endif

// Camera fade: smoke passing through the player does not fill the screen. Far <= Near = off.
half PSXParticleCameraFade(float eyeDepth)
{
    // Branchless (per vertex, cheap): FXC warns on a [branch] inside a value-returning helper.
    half fade = saturate((eyeDepth - _CameraFadeNear) / max(_CameraFadeFar - _CameraFadeNear, 1e-4));
    return _CameraFadeFar > _CameraFadeNear ? fade : 1.0;
}

Varyings PSXParticlesVertex(Attributes input)
{
    Varyings output = (Varyings)0;

    float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
    output.positionCS = PSXSnapClipPositionStrength(TransformWorldToHClip(positionWS), _SnapStrength);
    output.uv = TRANSFORM_TEX(input.texcoord, _BaseMap);
    output.positionWS = positionWS;

    half4 color = input.color * _BaseColor;
#if !defined(_PSX_UNLIT)
    half3 normalWS = NormalizeNormalPerVertex(TransformObjectToWorldNormal(input.normalOS));
    color.rgb *= PSXParticleVertexLight(positionWS, normalWS);
#endif

    // View-space depth rather than positionCS.w so it also works for orthographic cameras.
    float eyeDepth = -TransformWorldToView(positionWS).z;
    color.a *= PSXParticleCameraFade(eyeDepth);

    output.color = color;

    float fog = 1.0;
    if (DistanceFogAvailable() && IsFogEnabled())
        fog = DistanceFogOcclusionFactor(max(eyeDepth - _ProjectionParams.y, 0.0));
    output.fogAndEyeDepth = float2(fog, eyeDepth);

    return output;
}

half4 PSXParticlesFragment(Varyings input) : SV_Target
{
    PSXSphereClip(input.positionWS, input.positionCS.xy);
    half4 texel = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv);
    texel.rgb = PSXQuantizeColor(texel.rgb, _TextureColorBits);
    half4 color = texel * input.color;

#if defined(_ALPHATEST_ON)
    clip(color.a - _Cutoff);
#endif

#if defined(_SOFTPARTICLES_ON)
    // Soft particles: fade where the quad intersects geometry. URP copies scene depth after
    // opaques, so particles are not in it.
    {
        float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
        float rawDepth = SampleSceneDepth(screenUV);
        float sceneZ = (unity_OrthoParams.w == 0) ? LinearEyeDepth(rawDepth, _ZBufferParams) : LinearDepthToEyeDepth(rawDepth);
        color.a *= saturate((sceneZ - input.fogAndEyeDepth.y) / max(_SoftParticlesDistance, 1e-3));
    }
#endif

    half fog = input.fogAndEyeDepth.x;

    // Output is premultiplied (Blend One ...): one formula for Alpha and Additive; only the fog target color differs.
#if defined(_ALPHAMODULATE_ON)
    // Multiply: alpha and fog pull toward white (no change). No exposure: this is a ratio, not light.
    return half4(lerp(half3(1.0, 1.0, 1.0), color.rgb, color.a * fog), 1.0);
#else
    #if defined(_PSX_ADDITIVE)
    // Additive fades to black in fog: adding fog color would shine it through walls.
    half3 rgb = color.rgb * fog;
    #else
    half3 rgb = lerp(half3(unity_FogColor.rgb), color.rgb, fog);
    #endif
    rgb = PSXClipToLdr(ClampExposed(GetPreExposureMultiplier() * rgb)) * color.a;
    return half4(rgb, color.a);
#endif
}

// FogSplitDepth pass (see PSXLitParticles.shader): depth where the particle is denser than _FogSplitCutoff.
// Same snapped position and alpha (texture x color x camera fade) as the visible pass.
struct FogSplitVaryings
{
    float4 positionCS : SV_POSITION;
    float2 uv         : TEXCOORD0;
    half   alpha      : TEXCOORD1;
    float3 positionWS : TEXCOORD2;
};

FogSplitVaryings PSXParticlesFogSplitVertex(Attributes input)
{
    FogSplitVaryings output = (FogSplitVaryings)0;
    float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
    output.positionCS = PSXSnapClipPositionStrength(TransformWorldToHClip(positionWS), _SnapStrength);
    output.uv = TRANSFORM_TEX(input.texcoord, _BaseMap);
    output.positionWS = positionWS;
    output.alpha = input.color.a * _BaseColor.a * PSXParticleCameraFade(-TransformWorldToView(positionWS).z);
    return output;
}

half4 PSXParticlesFogSplitFragment(FogSplitVaryings input) : SV_Target
{
    PSXSphereClip(input.positionWS, input.positionCS.xy);
    clip(SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).a * input.alpha - _FogSplitCutoff);
    return 0;
}

#endif
