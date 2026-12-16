#ifndef IRONMAW_PSX_LIT_DEPTH_PASSES_INCLUDED
#define IRONMAW_PSX_LIT_DEPTH_PASSES_INCLUDED

// DepthOnly and DepthNormals. Custom rather than URP's because they must repeat Forward's vertex
// snapping: otherwise the depth prepass (needed by SSAO and volumetric fog) is a pixel off from
// color and fog/SSAO crawl along polygon edges.

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PackNormalsTexture.hlsl"
#if defined(LOD_FADE_CROSSFADE)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
#endif

struct PSXDepthAttributes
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

struct PSXDepthVaryings
{
    float4 positionCS : SV_POSITION;
#if defined(_ALPHATEST_ON)
    float2 uv         : TEXCOORD0;
    float3 uvAffine   : TEXCOORD1;
    #if defined(_PSX_ATLAS_UV2)
    float  atlasIndex : TEXCOORD4;
    #endif
#endif
#if defined(PSX_DEPTH_NORMALS)
    half3  normalWS   : TEXCOORD2;
#endif
    float3 positionWS : TEXCOORD3;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

PSXDepthVaryings PSXDepthVertex(PSXDepthAttributes input)
{
    PSXDepthVaryings output = (PSXDepthVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
#if defined(_PSX_WIND)
    positionWS = PSXApplyWind(positionWS, input.color, PSX_ATLAS_INDEX(input));
#endif
#if defined(_PSX_WIRE)
    positionWS = PSXApplyWire(positionWS, NormalizeNormalPerVertex(TransformObjectToWorldNormal(input.normalOS)), input.texcoord.y);
#endif
    output.positionCS = PSXTransformWorldToHClip(positionWS);
    output.positionWS = positionWS;

#if defined(_ALPHATEST_ON)
    output.uv = TRANSFORM_TEX(input.texcoord, _BaseMap);
    output.uvAffine = PSXAffineUV(output.uv, output.positionCS);
    #if defined(_PSX_ATLAS_UV2)
    output.atlasIndex = input.atlasUV.x;
    #endif
#endif
#if defined(PSX_DEPTH_NORMALS)
    output.normalWS = NormalizeNormalPerVertex(TransformObjectToWorldNormal(input.normalOS));
#endif
    return output;
}

void PSXDepthClip(PSXDepthVaryings input)
{
    PSXSphereClip(input.positionWS, input.positionCS.xy);
#if defined(_ALPHATEST_ON)
    // Same affine UV as Forward, otherwise the alpha-clip cutout in depth would not match color.
    #if defined(_PSX_ATLAS_UV2)
    PSXAtlasEntry atlas = PSXAtlasFetchIndex(PSXAtlasIndexOf(input.atlasIndex));
    float2 uv = PSXResolveUVStrength(input.uv, input.uvAffine, atlas.affine);
    AlphaDiscard(PSXSampleAtlasAlbedo(uv, atlas).a, _Cutoff);
    #else
    float2 uv = PSXResolveUV(input.uv, input.uvAffine);
    AlphaDiscard(PSXSampleAlbedoAlpha(uv).a, _Cutoff);
    #endif
#endif
#if defined(LOD_FADE_CROSSFADE)
    LODFadeCrossFade(input.positionCS);
#endif
}

half PSXDepthOnlyFragment(PSXDepthVaryings input) : SV_TARGET
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    PSXDepthClip(input);
    return input.positionCS.z;
}

#if defined(PSX_DEPTH_NORMALS)
half4 PSXDepthNormalsFragment(PSXDepthVaryings input) : SV_TARGET
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    PSXDepthClip(input);
    return half4(PackNormalWSToTexture(NormalizeNormalPerPixel(input.normalWS)), 0.0);
}
#endif

#endif
