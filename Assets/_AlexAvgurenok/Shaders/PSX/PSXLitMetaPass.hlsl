#ifndef IRONMAW_PSX_LIT_META_PASS_INCLUDED
#define IRONMAW_PSX_LIT_META_PASS_INCLUDED

// Meta pass (albedo/emission for the lightmapper, e.g. the baked train light). Same as URP's SimpleLit meta, plus
// the kit atlas: albedo comes from the array slice x palette tint of the entry in vertex alpha, so bounce light off
// atlas surfaces keeps their real color instead of the placeholder Base Map. Vertex color RGB (grime) is not used,
// as before the atlas.

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/MetaInput.hlsl"

struct PSXMetaAttributes
{
    float4 positionOS : POSITION;
    float3 normalOS   : NORMAL;
    float2 uv0        : TEXCOORD0;
    float2 uv1        : TEXCOORD1;
    float2 uv2        : TEXCOORD2;
    half4  color      : COLOR;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct PSXMetaVaryings
{
    float4 positionCS : SV_POSITION;
    float2 uv         : TEXCOORD0;
    half   entry      : TEXCOORD3;
#ifdef EDITOR_VISUALIZATION
    float2 VizUV      : TEXCOORD1;
    float4 LightCoord : TEXCOORD2;
#endif
};

PSXMetaVaryings PSXVertexMeta(PSXMetaAttributes input)
{
    PSXMetaVaryings output = (PSXMetaVaryings)0;
    output.positionCS = UnityMetaVertexPosition(input.positionOS.xyz, input.uv1, input.uv2);
    output.uv = TRANSFORM_TEX(input.uv0, _BaseMap);
    output.entry = input.color.a;
#ifdef EDITOR_VISUALIZATION
    UnityEditorVizData(input.positionOS.xyz, input.uv0, input.uv1, input.uv2, output.VizUV, output.LightCoord);
#endif
    return output;
}

half4 PSXFragmentMeta(PSXMetaVaryings input) : SV_Target
{
    MetaInput metaInput = (MetaInput)0;
#if defined(_PSX_ATLAS)
    PSXAtlasEntry atlas = PSXAtlasFetch(input.entry);
    metaInput.Albedo = PSXSampleAtlasAlbedo(input.uv, atlas).rgb; // glow entries do not emit into the bake, as before
#else
    metaInput.Albedo = _BaseColor.rgb * SampleBaseMap(input.uv).rgb;
    metaInput.Emission = SampleEmission(input.uv);
#endif
#ifdef EDITOR_VISUALIZATION
    metaInput.VizUV = input.VizUV;
    metaInput.LightCoord = input.LightCoord;
#endif
    return UnityMetaFragment(metaInput);
}
#endif
