#ifndef IRONMAW_PSX_LIT_INPUT_INCLUDED
#define IRONMAW_PSX_LIT_INPUT_INCLUDED

// Shared input for ALL PSX Lit passes. UnityPerMaterial must be byte-identical across passes or
// the shader drops out of the SRP Batcher, so it lives only here.

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/SurfaceData.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
#include "Packages/com.unity.render-pipelines.universal/Shaders/Utils/NormalMap.hlsl"
#include "Packages/com.unity.render-pipelines.universal/Shaders/Utils/Emission.hlsl"

CBUFFER_START(UnityPerMaterial)
    float4 _BaseMap_ST;
    float4 _BaseMap_TexelSize;
    half4  _BaseColor;
    half4  _EmissionColor;
    half4  _SpecColor;
    half4  _GlowColor; // Flat always-on glow, no keyword (runtime-set: Anomalous Remnants). Black = none.
    half   _Cutoff;
    half   _InkFoliage;
    half   _BumpScale;
    half   _Shininess;
    half   _VertexColorStrength;
    half   _WrapLighting;
    half   _LightSteps;
    half   _LightTexelSnap;
    half   _LightDither;
    half   _LightNoise;
    half   _LightNoiseScale;
    half   _LightClamp;
    half   _VertexLightClamp;
    half   _TextureColorBits;
    half   _SnapStrength;
    half   _AffineStrength;
    half   _AffineMaxTexels;
    half   _AffineLighting;
    half   _ShadowTexelSnap;
    half   _ShadowNormalOffset;
    half   _VertexColorAlphaAO;
    half4  _SnowColor;
    half   _SnowAmount;
    half   _SnowBreakup;
    half   _SnowDither;
    half   _WindTrunk;
    half   _WindTrunkStiffness;
    half   _WindLeaf;
    half   _WindLeafSpeed;
    half   _WindLeafScale;
    half   _WireMinPixels;
    half   _TrainBakedScale;
    half   _DecalVertexAlphaFade;
CBUFFER_END

// Since URP 6000.7 the material declares its own textures and getters (SurfaceInput.hlsl is obsolete):
// stock ShadowCasterPass / SimpleLitMetaPass and Utils/NormalMap, Utils/Emission call
// SampleBaseMap / SampleBumpMap / SampleEmissionMap, which only the shader's *Input.hlsl declares.
TEXTURE2D(_BaseMap);        SAMPLER(sampler_BaseMap);
TEXTURE2D(_BumpMap);        SAMPLER(sampler_BumpMap);
TEXTURE2D(_EmissionMap);    SAMPLER(sampler_EmissionMap);

half4 GetEmissionColor()            { return _EmissionColor; }
half  GetBumpScale()                { return _BumpScale; }
#if defined(_PSX_DECAL)
// Decal mode. Transparent pixels in the decal atlas are not empty: they hold noise with alpha 1-31
// and random white/black color. Alpha Clip cuts it cleanly at mip 0, but mips average color
// ignoring alpha, so at grazing angles glyph edges pass the threshold with noise color (white specks).
// So no mips here: 4 mip-0 samples on an RGSS grid inside the pixel footprint, clip by majority
// (>= 2 of 4 visible), color = average of visible samples only. Up close all 4 hit one texel,
// staying as sharp as Point filtering.
half4 PSXDecalTap(float2 uv, inout half visible)
{
    half4 s = SAMPLE_TEXTURE2D_LOD(_BaseMap, sampler_BaseMap, uv, 0);
    half w = step(_Cutoff, s.a * _BaseColor.a);
    visible += w;
    return s * w;
}

half4 SampleBaseMap(float2 uv)
{
    float2 dx = ddx(uv);
    float2 dy = ddy(uv);
    half visible = 0.0;
    half4 sum = PSXDecalTap(uv + dx * -0.125 + dy * -0.375, visible)
              + PSXDecalTap(uv + dx *  0.375 + dy * -0.125, visible)
              + PSXDecalTap(uv + dx *  0.125 + dy *  0.375, visible)
              + PSXDecalTap(uv + dx * -0.375 + dy *  0.125, visible);
    half4 color = sum / max(visible, 1.0);
    color.a = visible >= 2.0 ? color.a : 0.0;
    return color;
}
#else
half4 SampleBaseMap(float2 uv)      { return SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv); }
#endif
half4 SampleBumpMap(float2 uv)      { return SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, uv); }
half4 SampleEmissionMap(float2 uv)  { return SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, uv); }

// _PSX_SnapParams, vertex snapping and PSXQuantizeColor are shared with PSX Lit Particles.
#include "PSXCommon.hlsl"

// Geometry

// Vertex snapping to the virtual screen grid in NDC. Must be called identically in every pass that
// writes screen depth (Forward, DepthOnly, DepthNormals), otherwise with a depth prepass (SSAO, fog)
// Forward is a pixel off from depth. ShadowCaster intentionally does NOT use it.
float4 PSXSnapClipPosition(float4 positionCS)
{
    return PSXSnapClipPositionStrength(positionCS, _SnapStrength);
}

float4 PSXTransformWorldToHClip(float3 positionWS)
{
    return PSXSnapClipPosition(PSXWorldToHClipCameraRelative(positionWS));
}

#if defined(_PSX_ATLAS) || defined(_PSX_ATLAS_UV2)
// Atlas: one material for many surfaces. Palette (RGBAHalf, linear, 256 x N, fetched with two texel loads, no filtering):
// row 0 = tint rgb (HDR for glow), vertex color strength; row 1 = array slice, snow amount, affine strength.
// _PSX_ATLAS (KitAtlasBuilder): the entry index is the vertex alpha, constant per face.
// _PSX_ATLAS_UV2 (ForestAtlasBuilder): the index is Mesh.uv3.x, so vertex alpha stays free for vegetation AO and RGB for
// wind weights. It also reads row 1 a = alpha-as-AO flag, row 2 = wind trunk, stiffness, leaf, leaf speed, row 3 r = leaf scale,
// and works in the vertex stage (wind) and in the alpha-clip depth/shadow passes (slice for the cutout).
TEXTURE2D_ARRAY(_AtlasArray);   SAMPLER(sampler_AtlasArray);
TEXTURE2D(_AtlasPalette);

struct PSXAtlasEntry
{
    half3 tint;
    half  vertexColor;
    float slice;
    half  snow;
    half  affine;
#if defined(_PSX_ATLAS_UV2)
    half  alphaAO;
#endif
};

PSXAtlasEntry PSXAtlasFetchIndex(int index)
{
    half4 a = LOAD_TEXTURE2D(_AtlasPalette, int2(index, 0));
    half4 b = LOAD_TEXTURE2D(_AtlasPalette, int2(index, 1));
    PSXAtlasEntry e;
    e.tint = a.rgb;
    e.vertexColor = a.a;
    e.slice = round(b.r);
    e.snow = b.g;
    e.affine = b.b;
#if defined(_PSX_ATLAS_UV2)
    e.alphaAO = b.a;
#endif
    return e;
}

PSXAtlasEntry PSXAtlasFetch(half vertexAlpha)
{
    return PSXAtlasFetchIndex((int)round(saturate(vertexAlpha) * 255.0));
}

#if defined(_PSX_ATLAS_UV2)
int PSXAtlasIndexOf(float uv2x) { return (int)round(uv2x); }
// Alpha-clip depth and shadow passes only need the slice.
float PSXAtlasSliceOf(float uv2x) { return round(LOAD_TEXTURE2D(_AtlasPalette, int2(PSXAtlasIndexOf(uv2x), 1)).r); }
#endif
#endif

#if defined(_PSX_ATLAS_UV2)
    #define PSX_ATLAS_INDEX(input) ((input).atlasUV.x)
#else
    #define PSX_ATLAS_INDEX(input) 0.0
#endif

// Wind (_PSX_WIND): the ANGRY MESH Nature Pack formula, without its global wind-arrow component.
// Globals written by PSXWeather (C#):
//   _PSX_WindParams    x = amplitude, m; y = speed; z = world wave scale; w = 1 if the component
//                      exists (otherwise the defaults below are used, so assets sway in previews too);
//   _PSX_WindDirection xyz = world direction (horizontal, normalized); w = constant lean along the
//                      wind as a fraction of amplitude (vendor's "1 - Stiffness");
//   _PSX_WindPhase     x = phase offset that keeps t * speed continuous while the storm changes speed.
// Weights live in vertex color, as in the vendor: R = trunk bend (0 at root, 1 at top),
// B = leaf/card flutter; A = AO (see _VertexColorAlphaAO).
// Must be called IDENTICALLY in all passes (Forward, DepthOnly, DepthNormals, ShadowCaster):
// a depth prepass mismatched with color would fringe fog/SSAO on swaying branches.
float4 _PSX_WindParams;
float4 _PSX_WindDirection;
float4 _PSX_WindPhase;

struct PSXWindShape
{
    float trunk;      // amplitude scale
    float stiffness;  // exponent on the R weight
    float leaf;       // leaf amplitude
    float leafSpeed;
    float leafScale;
};

PSXWindShape PSXMaterialWindShape()
{
    PSXWindShape w;
    w.trunk = _WindTrunk;
    w.stiffness = _WindTrunkStiffness;
    w.leaf = _WindLeaf;
    w.leafSpeed = _WindLeafSpeed;
    w.leafScale = _WindLeafScale;
    return w;
}

#if defined(_PSX_ATLAS_UV2)
// Per atlas entry: every vegetation material keeps its own wind feel inside one shared material.
PSXWindShape PSXAtlasWindShape(float uv2x)
{
    int index = PSXAtlasIndexOf(uv2x);
    half4 a = LOAD_TEXTURE2D(_AtlasPalette, int2(index, 2));
    half4 b = LOAD_TEXTURE2D(_AtlasPalette, int2(index, 3));
    PSXWindShape w;
    w.trunk = a.r;
    w.stiffness = a.g;
    w.leaf = a.b;
    w.leafSpeed = a.a;
    w.leafScale = b.r;
    return w;
}
#endif

float3 PSXWindOffsetWS(float3 positionWS, half4 color, PSXWindShape shape)
{
    bool configured = _PSX_WindParams.w > 0.5;
    float amplitude = configured ? _PSX_WindParams.x : 0.2;
    float speed = configured ? _PSX_WindParams.y : 4.0;
    float scale = configured ? _PSX_WindParams.z : 0.5;
    float3 direction = configured ? _PSX_WindDirection.xyz : float3(0.0, 0.0, 1.0);
    float lean = configured ? _PSX_WindDirection.w : 0.5;

    float t = _TimeParameters.x;
    float phase = t * speed + (configured ? _PSX_WindPhase.x : 0.0);
    // Gusts: the phase speeds up and slows down (sin(t/2)), as in the vendor.
    float gust = speed * sin(t * 0.5);

    float trunkWeight = pow(abs(color.r), shape.stiffness);
    float trunkAmplitude = amplitude * shape.trunk;
    float trunk = (sin(positionWS.z * scale + gust + phase) + lean) * trunkAmplitude * trunkWeight;

    float leafAmplitude = amplitude * shape.leaf * color.b;
    float leafSpeed = speed * shape.leafSpeed;
    float leafScale = scale * shape.leafScale;
    float leafPhase = phase * shape.leafSpeed;
    float leaf = (sin(positionWS.z * leafScale + leafSpeed * sin(t * 0.5) + leafPhase) + lean)
               * leafAmplitude * trunkWeight;
    float leafUp = sin(positionWS.y * leafScale + leafPhase) * leafAmplitude;

    return direction * (trunk + leaf) + float3(0.0, leafUp, 0.0);
}

// atlasIndex: Mesh.uv3.x under _PSX_ATLAS_UV2 (PSX_ATLAS_INDEX), ignored otherwise.
float3 PSXApplyWind(float3 positionWS, half4 color, float atlasIndex)
{
#if defined(_PSX_WIND)
    #if defined(_PSX_ATLAS_UV2)
    PSXWindShape shape = PSXAtlasWindShape(atlasIndex);
    #else
    PSXWindShape shape = PSXMaterialWindShape();
    #endif
    positionWS += PSXWindOffsetWS(positionWS, color, shape);
#endif
    return positionWS;
}

// Wire (_PSX_WIRE): PowerLineWires meshes are prisms with radial normals and the radius in uv.y. The vertex
// moves out along its normal until the wire is _WireMinPixels wide on screen (pixel size at its view depth),
// so far spans stay a continuous line instead of sub-pixel dashes (the material also needs Vertex Snapping 0:
// the 240-row snap grid collapses anything thinner than a cell). Same call in Forward and both depth passes;
// ShadowCaster keeps the true radius (wires cast no shadows by default).
float3 PSXApplyWire(float3 positionWS, float3 normalWS, float radius)
{
#if defined(_PSX_WIRE)
    float depth = max(-TransformWorldToView(positionWS).z, 0.0);
    float pixelWS = unity_OrthoParams.w > 0.5
        ? 2.0 * unity_OrthoParams.y / _ScreenParams.y
        : depth * 2.0 / (abs(UNITY_MATRIX_P._m11) * _ScreenParams.y);   // _m11 < 0 when rendering flipped into a texture
    float target = max(radius, 0.5 * _WireMinPixels * pixelWS);
    positionWS += normalWS * (target - radius);
#endif
    return positionWS;
}

// Affine texturing: uv*w and w are interpolated perspective-correct, and their per-pixel quotient
// gives screen-linear interpolation, the "swimming" PS1 texture. Works on any API, unlike noperspective.
// The affine weight must be > 0 at EVERY vertex. Triangles crossing behind the camera are clipped at
// the near plane with attributes interpolated linearly, including A*w; with w < 0 the division
// produced garbage (N.L up to 11 lighting up Bloom, or negative light -> NaN in Light Steps).
// With weights > 0 the result is always a convex combination of vertex values.
float PSXAffineWeight(float4 positionCS)
{
    return max(positionCS.w, _ProjectionParams.y);
}

float3 PSXAffineUV(float2 uv, float4 positionCS)
{
    float w = PSXAffineWeight(positionCS);
    return float3(uv * w, w);
}

// Affine UV deviation from the correct UV is clamped to _AffineMaxTexels texels. Affine error grows
// with on-screen triangle size and depth range; on huge polygons (a 46 m car floor) it would smear
// the texture into stripes. The clamp is continuous and both interpolations agree along shared edges, so no seams.
float2 PSXResolveUVStrength(float2 perspectiveUV, float3 affineUV, half strength)
{
    float2 affine = affineUV.xy / max(affineUV.z, 1e-5);
    float2 delta = (affine - perspectiveUV) * strength;
    float2 maxDelta = _AffineMaxTexels * _BaseMap_TexelSize.xy;
    return perspectiveUV + clamp(delta, -maxDelta, maxDelta);
}

float2 PSXResolveUV(float2 perspectiveUV, float3 affineUV)
{
    float2 affine = affineUV.xy / max(affineUV.z, 1e-5);
    float2 delta = (affine - perspectiveUV) * _AffineStrength;
    float2 maxDelta = _AffineMaxTexels * _BaseMap_TexelSize.xy;
    return perspectiveUV + clamp(delta, -maxDelta, maxDelta);
}

// Color (PSXQuantizeColor is in PSXCommon.hlsl).
half4 PSXSampleAlbedoAlpha(float2 uv)
{
    half4 albedoAlpha = SampleBaseMap(uv);
    albedoAlpha.rgb = PSXQuantizeColor(albedoAlpha.rgb, _TextureColorBits);
    return albedoAlpha * _BaseColor;
}

#if defined(_PSX_ATLAS) || defined(_PSX_ATLAS_UV2)
half4 PSXSampleAtlasAlbedo(float2 uv, PSXAtlasEntry e)
{
    half4 albedo = SAMPLE_TEXTURE2D_ARRAY(_AtlasArray, sampler_AtlasArray, uv, e.slice);
    albedo.rgb = PSXQuantizeColor(albedo.rgb, _TextureColorBits) * e.tint;
    return albedo * _BaseColor;
}
#endif

#endif
