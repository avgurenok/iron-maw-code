#ifndef IRONMAW_PSX_LIT_SHADOW_PASS_INCLUDED
#define IRONMAW_PSX_LIT_SHADOW_PASS_INCLUDED

// ShadowCaster. Mirrors URP Shaders/ShadowCasterPass.hlsl with custom structs so shadows sway with
// trees (_PSX_WIND reads vertex color, which URP's Attributes lacks). No vertex snapping or affine
// mapping on purpose: shadows use undistorted geometry.

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"

// Set by ShadowUtils.SetupShadowCasterConstantBuffer: direction for directional lights,
// position for point/spot lights (direction is per vertex).
float3 _LightDirection;
float3 _LightPosition;

// Owner body shadow push (OwnerBodyShadow.cs): the owner's networked body (renderingLayerMask bit 7) is drawn only as a
// shadow; its first-person clone stands in the same volume, so the old body's shadow-map depth is pushed AWAY from the
// light along the light ray (the ground projection stays). x = owner feet Y, y = push at the feet (m), z = push on the
// body (m), w = unused; _PSXOwnerShadowRamp = (height where the push starts to grow, height where it is full) above the
// feet. Globals default to 0: no push, every other caster is untouched.
float4 _PSXOwnerShadow;
float4 _PSXOwnerShadowRamp;
#define PSX_OWNER_BODY_LAYER_BIT 128u

struct PSXShadowAttributes
{
    float4 positionOS : POSITION;
    float3 normalOS   : NORMAL;
    float2 texcoord   : TEXCOORD0;
#if defined(_PSX_WIND)
    half4  color      : COLOR;
#endif
#if defined(_PSX_ATLAS_UV2)
    float2 atlasUV    : TEXCOORD2; // Mesh.uv3: x = palette entry (wind shape, alpha-clip slice)
#endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct PSXShadowVaryings
{
#if defined(_ALPHATEST_ON)
    float2 uv         : TEXCOORD0;
    #if defined(_PSX_ATLAS_UV2)
    float  atlasIndex : TEXCOORD1;
    #endif
#endif
    float4 positionCS : SV_POSITION;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

PSXShadowVaryings PSXShadowPassVertex(PSXShadowAttributes input)
{
    PSXShadowVaryings output = (PSXShadowVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);

#if defined(_ALPHATEST_ON)
    output.uv = TRANSFORM_TEX(input.texcoord, _BaseMap);
    #if defined(_PSX_ATLAS_UV2)
    output.atlasIndex = input.atlasUV.x;
    #endif
#endif

    float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
#if defined(_PSX_WIND)
    positionWS = PSXApplyWind(positionWS, input.color, PSX_ATLAS_INDEX(input));
#endif
    float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
#if _CASTING_PUNCTUAL_LIGHT_SHADOW
    float3 lightDirectionWS = normalize(_LightPosition - positionWS);
#else
    float3 lightDirectionWS = _LightDirection;
#endif
    if (_PSXOwnerShadow.z > 0.0 && (GetMeshRenderingLayer() & PSX_OWNER_BODY_LAYER_BIT) != 0u)
    {
        float height = positionWS.y - _PSXOwnerShadow.x;
        float push = lerp(_PSXOwnerShadow.y, _PSXOwnerShadow.z, smoothstep(_PSXOwnerShadowRamp.x, _PSXOwnerShadowRamp.y, height));
        positionWS -= lightDirectionWS * push;
    }
    output.positionCS = ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS)));
    return output;
}

half4 PSXShadowPassFragment(PSXShadowVaryings input) : SV_TARGET
{
    UNITY_SETUP_INSTANCE_ID(input);
#if defined(_ALPHATEST_ON)
    #if defined(_PSX_ATLAS_UV2)
    AlphaDiscard(SAMPLE_TEXTURE2D_ARRAY(_AtlasArray, sampler_AtlasArray, input.uv, PSXAtlasSliceOf(input.atlasIndex)).a * _BaseColor.a, _Cutoff);
    #else
    AlphaDiscard(SampleBaseMap(input.uv).a * _BaseColor.a, _Cutoff);
    #endif
#endif
#if defined(LOD_FADE_CROSSFADE)
    LODFadeCrossFade(input.positionCS);
#endif
    return 0;
}

#endif
