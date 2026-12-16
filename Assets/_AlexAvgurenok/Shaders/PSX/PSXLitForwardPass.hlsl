#ifndef IRONMAW_PSX_LIT_FORWARD_PASS_INCLUDED
#define IRONMAW_PSX_LIT_FORWARD_PASS_INCLUDED

// Hard unblurred shadows. URP samples the shadowmap via sampler_LinearClampCompare, a hardware
// bilinear 2x2 PCF that smears the shadow edge over a whole texel even with Hard Shadows. A Point
// sampler cannot be forced everywhere (GLES3/WebGL has no inline samplers; URP creates the RT bilinear),
// so we snap the coordinate to the texel center: bilinear sampling there returns one texel, like Point
// on any API. Overridden before Shadows.hlsl is included (via Lighting.hlsl), where the macro expands.
//
// Where the atlas size comes from - two dead ends already hit:
//  - shadowMap.GetDimensions(): on GLES3/WebGL hlslcc emits a SECOND plain sampler2D on the same
//    texture next to sampler2DShadow; with compare mode on, WebGL rejects EVERY draw call
//    ("Mismatch between texture format and sampler type") and all PSX objects vanish in the web build.
//    Works on D3D/Metal/Vulkan, so the editor hides it.
//  - samplingData.shadowmapSize (_MainLightShadowmapSize / _AdditionalShadowmapSize): URP fills these
//    ONLY with supportsSoftShadows; our shadows are hard, so it is 0 and dividing by 0 breaks shadows.
// So PSXShadowAtlasSizeFeature (runs after each camera's shadow pass, on Web_Renderer) writes the real
// atlas sizes to _PSX_ShadowAtlasSizes (xy = main light, zw = additional), and the fragment picks the
// pair into psx_ShadowAtlasSize (static = thread-local state, not a uniform) before sampling.
// Size 0 (no feature: previews, edit mode) means no snap: regular PCF, shadows still present.
float4 _PSX_ShadowAtlasSizes;
static float2 psx_ShadowAtlasSize = float2(0.0, 0.0);

float2 PSXShadowTexelCenter(float2 uv, float2 size)
{
    return size.x > 0.0 ? (floor(uv * size) + 0.5) / size : uv;
}

#undef SAMPLE_TEXTURE2D_SHADOW
#define SAMPLE_TEXTURE2D_SHADOW(textureName, samplerName, coord3)     textureName.SampleCmpLevelZero(samplerName, PSXShadowTexelCenter((coord3).xy, psx_ShadowAtlasSize), (coord3).z)

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Assets/_AlexAvgurenok/Shaders/Lighting/InteriorLightVolumes.hlsl"
#include "Assets/_AlexAvgurenok/Shaders/Lighting/SunShelters.hlsl"
#include "PSXLights.hlsl"
#include "Assets/_AlexAvgurenok/Shaders/Lighting/TrainBakedLight.hlsl"
#if defined(LOD_FADE_CROSSFADE)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
#endif

// Lighting model
//
// _PSXLIGHTING_VERTEX (default): PS1-style Gouraud plus per-pixel shadows:
//   * all lighting (N.L, attenuation, spot cone, specular) is computed per VERTEX, saturated there
//     and interpolated linearly across the triangle, giving the PS1 per-polygon light staircase;
//   * shadows and cookies are per PIXEL, applied as a mask. Exact for the main light. For additional
//     lights the mask is a ratio F = sum(Pi*Si) / sum(Pi), Pi = unshadowed pixel contribution,
//     Si = shadow. Exact for one light, a weighted approximation for several.
//   Shadows are per pixel because all lamps and the flashlight cast them; per vertex they would vanish.
//   The cone stays per vertex on purpose: in the mask it broke the ratio with several flashlights nearby.
//   REQUIRES DENSE MESHES. A 40 m cube with four vertices per face cannot be vertex-lit.
// _PSXLIGHTING_PIXEL: regular per-pixel Lambert (like Simple Lit without specular) plus all PSX
//   geometry and color processing. For large primitive architecture and close-ups.

// Normal map only in pixel mode: vertex lighting runs before a texture normal exists. Intended:
// Vertex props stay PS1-flat, Pixel architecture keeps relief under the flashlight.
#if defined(_NORMALMAP) && defined(_PSXLIGHTING_PIXEL)
    #define PSX_NORMALMAP 1
#endif

struct Attributes
{
    float4 positionOS       : POSITION;
    float3 normalOS         : NORMAL;
#if defined(PSX_NORMALMAP)
    float4 tangentOS        : TANGENT;
#endif
    float2 texcoord         : TEXCOORD0;
    float2 staticLightmapUV : TEXCOORD1; // stock lightmap or baked train light
#if defined(_VERTEXCOLOR_ON) || defined(_PSX_WIND)
    half4  color            : COLOR;
#endif
#if defined(_PSX_ATLAS_UV2)
    float2 atlasUV          : TEXCOORD2; // Mesh.uv3: x = palette entry
#endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct Varyings
{
    float4 positionCS        : SV_POSITION;
    float2 uv                : TEXCOORD0;
    float3 uvAffine          : TEXCOORD1;
    // Camera-relative: far from the origin absolute world positions have mm steps, and their ddx/ddy
    // (light and shadow texel snap) turn into per-pixel noise on close surfaces (speckled body and floor).
    float3 positionRWS       : TEXCOORD2;
    half3  normalWS          : TEXCOORD3;
    // rgb = per-vertex ambient (SH); a = per-vertex main light Lambert (VERTEX mode only).
    // In VERTEX mode all vertex lighting is premultiplied by PSXAffineWeight (see below).
    float4 ambientAndMain    : TEXCOORD4;
#if defined(_PSXLIGHTING_VERTEX)
    // xyz = sum of additional lights per vertex (float: intensities are HDR, in the hundreds);
    // w = affine interpolation weight that all vertex lighting is divided by in the pixel.
    float4 vertexAdditional  : TEXCOORD5;
    #if defined(_PSX_SPECULAR)
    float4 vertexSpecular    : TEXCOORD6; // rgb = additional lights specular, a = main light specular
    #endif
#endif
#if defined(_VERTEXCOLOR_ON)
    half4  color             : TEXCOORD7;
#endif
    float2 staticLightmapUV  : TEXCOORD8;
#if defined(PSX_NORMALMAP)
    half4  tangentWS         : TEXCOORD9; // w = bitangent sign
#endif
#if defined(_PSX_ATLAS_UV2)
    float  atlasIndex        : TEXCOORD10;
#endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

// Lights (PSXLight, PSXGetAdditionalLight and PSX_ALL_LIGHTS_* are in PSXLights.hlsl, shared with particles).

// Wrapped Lambert: with _WrapLighting > 0 the terminator moves past the equator so coarse low-poly
// models do not split hard into light and dark halves.
half PSXDiffuse(half3 normalWS, half3 lightDirection)
{
    half ndotl = dot(normalWS, lightDirection);
    return saturate((ndotl + _WrapLighting) / (1.0 + _WrapLighting));
}

half PSXSpecular(half3 normalWS, half3 lightDirection, half3 viewDirWS)
{
    half3 halfDir = SafeNormalize(float3(lightDirection) + float3(viewDirWS));
    half ndoth = saturate(dot(normalWS, halfDir));
    // Specular only on the lit side, otherwise it leaks through the object in vertex mode.
    return pow(ndoth, _Shininess) * step(0.0, dot(normalWS, lightDirection));
}

// Vertex

Varyings PSXLitPassVertex(Attributes input)
{
    Varyings output = (Varyings)0;

    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
#if defined(_PSX_WIND)
    positionWS = PSXApplyWind(positionWS, input.color, PSX_ATLAS_INDEX(input));
#endif
    half3 normalWS = NormalizeNormalPerVertex(TransformObjectToWorldNormal(input.normalOS));
#if defined(_PSX_WIRE)
    positionWS = PSXApplyWire(positionWS, normalWS, input.texcoord.y);
#endif

    output.positionCS = PSXTransformWorldToHClip(positionWS);
    output.positionRWS = positionWS - GetCameraPositionWS();
    output.normalWS = normalWS;
    output.uv = TRANSFORM_TEX(input.texcoord, _BaseMap);
    output.uvAffine = PSXAffineUV(output.uv, output.positionCS);

#if defined(_VERTEXCOLOR_ON)
    output.color = input.color;
#endif
#if defined(_PSX_ATLAS_UV2)
    output.atlasIndex = input.atlasUV.x;
#endif
#if defined(PSX_NORMALMAP)
    VertexNormalInputs normalInputs = GetVertexNormalInputs(input.normalOS, input.tangentOS);
    output.tangentWS = half4(normalInputs.tangentWS, input.tangentOS.w * GetOddNegativeScale());
#endif
#if defined(LIGHTMAP_ON)
    output.staticLightmapUV = input.staticLightmapUV * unity_LightmapST.xy + unity_LightmapST.zw;
#else
    output.staticLightmapUV = PSXTrainLightmapUV(input.staticLightmapUV);
    output.ambientAndMain.rgb = EvaluateAmbientProbeSRGB(normalWS);
#endif

// Unlit skips Gouraud lighting (no light loop per vertex).
#if defined(_PSXLIGHTING_VERTEX) && !defined(_PSX_UNLIT)
    Light mainLight = GetMainLight();
    output.ambientAndMain.a = PSXDiffuse(normalWS, mainLight.direction);
    float3 additional = 0;

    #if defined(_PSX_SPECULAR)
    half3 viewDirWS = GetWorldSpaceNormalizeViewDir(positionWS);
    output.vertexSpecular.a = PSXSpecular(normalWS, mainLight.direction, viewDirWS);
    #endif

    #if defined(_ADDITIONAL_LIGHTS) || defined(_ADDITIONAL_LIGHTS_VERTEX)
    uint lightCount = PSX_ALL_LIGHTS_COUNT;
    bool trainBaked = PSXHasTrainLight();
    [loop] for (uint i = 0; i < lightCount; ++i)
    {
        uint lightIndex = PSX_ALL_LIGHTS_INDEX(i);
        uint boxMask;
        bool confined = IMFindConfinedLight(_AdditionalLightsPosition[lightIndex].xyz, boxMask);
        // Interior lamp is already in the train lightmap.
        if (trainBaked && confined)
            continue;
        PSXLight light = PSXGetAdditionalLightUnmasked(lightIndex, positionWS);
        UNITY_BRANCH
        if (confined)
            light.attenuation *= IMInsideLightBoxes(boxMask, positionWS); // interior lamps stay inside the hull
        float3 radiance = light.color * light.attenuation;
        additional += radiance * PSXDiffuse(normalWS, light.direction);
        #if defined(_PSX_SPECULAR)
        output.vertexSpecular.rgb += radiance * PSXSpecular(normalWS, light.direction, viewDirWS);
        #endif
    }
    // Saturate vertex color BEFORE interpolation, like PS1. Otherwise 1/d^2 near a lamp gives hundreds
    // of units and Gouraud smears that peak over the whole triangle.
    additional = min(additional, _VertexLightClamp);
    #endif

    // Affine Gouraud: the PS1 interpolated vertex color screen-linearly, like UVs. Same trick as UVs:
    // interpolate L*s and s, divide in the pixel (s = 1 perspective, s = w affine).
    // noperspective is not an option: GLSL ES 3.0 (WebGL2) lacks it.
    float affineWeight = lerp(1.0, PSXAffineWeight(output.positionCS), _AffineLighting);
    output.ambientAndMain *= affineWeight;
    output.vertexAdditional = float4(additional * affineWeight, affineWeight);
    #if defined(_PSX_SPECULAR)
    output.vertexSpecular *= affineWeight;
    #endif
#endif

    return output;
}

// Pixel

struct PSXPixelLighting
{
    float3 masked;    // sum Pi*Si: final per-pixel light (PIXEL mode)
    float3 unmasked;  // sum Pi: mask ratio denominator (VERTEX mode)
    float3 specular;  // additional lights specular (PIXEL mode)
    float3 trainShadow; // sum Pi*(1 - Si) of interior lamps: shadow subtracted from the train lightmap
};

// Shadow lookup point (light and cookies still use the true position).
// 1. Snap to the Base Map texel: move the point within the triangle plane to the current texel
//    center, so shadow edges step in the object's own pixels, matching Point filtering. The UV->screen
//    Jacobian comes from derivatives; they are shared per 2x2 quad, so the snap is approximate on
//    edges and under strong affine warp, which is fine for the style. ~20 ALU, no branches/variants.
// 2. Receiver-side normal offset against self-shadow spikes on surfaces nearly parallel to the ray.
// Returns the screen-pixel offset from the current pixel to its texel cell center (coords in cells;
// tx, ty are their screen derivatives).
float2 PSXTexelCenterScreenOffset(float2 texel, float2 tx, float2 ty)
{
    float det = tx.x * ty.y - tx.y * ty.x;
    // Degenerate Jacobian (edge-on view): no snap.
    float invDet = abs(det) > 1e-10 ? 1.0 / det : 0.0;
    float2 dTexel = (floor(texel) + 0.5) - texel;
    float2 dScreen = float2(ty.y * dTexel.x - ty.x * dTexel.y, tx.x * dTexel.y - tx.y * dTexel.x) * invDet;
    // Cells wider than 64 px: quad-derivative extrapolation that far produces torn shadow stripes,
    // so skip the snap entirely (a clamp still drew the garbage).
    return any(abs(dScreen) > 64.0) ? 0.0 : dScreen;
}

// Moves any smooth value from the current pixel to the screen point offset by dScreen via linear
// extrapolation along derivatives. Interpolants are linear inside a triangle, so this is nearly exact.
#define PSX_SNAP(value, dScreen) ((value) + ddx(value) * (dScreen).x + ddy(value) * (dScreen).y)

// Grid that LIGHT steps on: Base Map texels, but not smaller than a screen pixel. With 1024^2 wall
// textures a texel is sub-pixel and noise would shimmer with camera motion, so use 2^k-texel cells
// like a mip level. Shadows do not do this (they have the shadow map grid).
struct PSXLightGrid
{
    float2 dScreen; // offset to cell center, in screen pixels
    float2 cell;    // integer cell index, for dithering
};

PSXLightGrid PSXGetLightGrid(float2 uv)
{
    float2 texel = uv * _BaseMap_TexelSize.zw;
    float2 tx = ddx(texel);
    float2 ty = ddy(texel);
    float texelsPerPixel = sqrt(abs(tx.x * ty.y - tx.y * ty.x));
    float cellSize = exp2(clamp(ceil(log2(max(texelsPerPixel, 1e-6))), 0.0, 8.0));
    float invCell = 1.0 / cellSize;

    PSXLightGrid grid;
    grid.dScreen = PSXTexelCenterScreenOffset(texel * invCell, tx * invCell, ty * invCell);
    grid.cell = floor(texel * invCell);
    return grid;
}

float3 PSXShadowPositionWS(float3 positionRWS, float2 uv, half3 normalWS)
{
    float2 texel = uv * _BaseMap_TexelSize.zw;
    float2 dScreen = PSXTexelCenterScreenOffset(texel, ddx(texel), ddy(texel));
    float3 snapOffset = ddx(positionRWS) * dScreen.x + ddy(positionRWS) * dScreen.y;

    return positionRWS + GetCameraPositionWS() + snapOffset * _ShadowTexelSnap + normalWS * _ShadowNormalOffset;
}


// Hash without sine (Dave Hoskins): sin loses precision on large arguments on mobile/WebGL.
float PSXHash13(float3 p)
{
    p = frac(p * 0.1031);
    p += dot(p, p.zyx + 31.32);
    return frac((p.x + p.y) * p.z);
}

// World-space value noise 0..1. Evaluated at the snapped position, so constant within a texel cell.
float PSXValueNoise(float3 p)
{
    float3 i = floor(p);
    float3 f = p - i;
    f = f * f * (3.0 - 2.0 * f);
    float n000 = PSXHash13(i);
    float n100 = PSXHash13(i + float3(1, 0, 0));
    float n010 = PSXHash13(i + float3(0, 1, 0));
    float n110 = PSXHash13(i + float3(1, 1, 0));
    float n001 = PSXHash13(i + float3(0, 0, 1));
    float n101 = PSXHash13(i + float3(1, 0, 1));
    float n011 = PSXHash13(i + float3(0, 1, 1));
    float n111 = PSXHash13(i + float3(1, 1, 1));
    return lerp(lerp(lerp(n000, n100, f.x), lerp(n010, n110, f.x), f.y),
                lerp(lerp(n001, n101, f.x), lerp(n011, n111, f.x), f.y), f.z);
}

void PSXAccumulateAdditionalLight(uint lightIndex, float3 positionWS, float3 shadowPositionWS,
                                  half3 normalWS, half3 viewDirWS, half4 shadowMask,
                                  inout PSXPixelLighting acc)
{
    // One confined-table search serves both the hull mask and the baked check (Web compile time).
    uint boxMask;
    bool confined = IMFindConfinedLight(_AdditionalLightsPosition[lightIndex].xyz, boxMask);
    PSXLight light = PSXGetAdditionalLightUnmasked(lightIndex, positionWS);
    UNITY_BRANCH
    if (confined)
        light.attenuation *= IMInsideLightBoxes(boxMask, positionWS); // interior lamps stay inside the hull
    half diffuse = PSXDiffuse(normalWS, light.direction);
    float3 radiance = light.color * light.attenuation;
    // Interior lamp on a baked renderer: its light is in the lightmap, only its shadow comes from here.
    bool baked = PSXHasTrainLight() && confined;
    if (!baked)
        acc.unmasked += radiance * diffuse;

    // Shadows are the most expensive part; skip where light cannot reach (attenuation = 0 or
    // diffuse = 0). The skip is exact: the mask would be multiplied by zero, and specular is zero too.
    UNITY_BRANCH
    if (light.attenuation * diffuse <= 0.0)
        return;

    psx_ShadowAtlasSize = _PSX_ShadowAtlasSizes.zw;
    half3 mask = AdditionalLightShadow(lightIndex, shadowPositionWS, light.direction, shadowMask,
                                       _AdditionalLightsOcclusionProbes[lightIndex]);

    if (baked)
    {
        acc.trainShadow += radiance * diffuse * (1.0 - mask);
        return;
    }

    acc.masked += radiance * diffuse * mask;
#if defined(_PSX_SPECULAR) && defined(_PSXLIGHTING_PIXEL)
    acc.specular += radiance * mask * PSXSpecular(normalWS, light.direction, viewDirWS);
#endif
}

PSXPixelLighting PSXEvaluateAdditionalLights(InputData inputData, float3 shadowPositionWS, half4 shadowMask)
{
    PSXPixelLighting acc = (PSXPixelLighting)0;

#if defined(_ADDITIONAL_LIGHTS) || defined(_ADDITIONAL_LIGHTS_VERTEX)
    float3 positionWS = inputData.positionWS;
    half3 normalWS = inputData.normalWS;
    half3 viewDirWS = inputData.viewDirectionWS;

    #if USE_CLUSTER_LIGHT_LOOP
    // ONE loop, ONE call site: extra directional lights first (they are not in clusters), then the
    // cluster lights - the same order as URP's two loops. URP's pattern (a directional loop plus
    // LIGHT_LOOP_BEGIN) inlines the whole per-light body twice, and on Web (ANGLE -> D3D11) that alone
    // cost ~30% of a lit variant's ~0.6 s first-draw compile (2026-12-10 bench). The cluster part
    // mirrors LIGHT_LOOP_BEGIN in URP RealtimeLights.hlsl; its subtractive-light check needs
    // LIGHTMAP_ON, which this shader never has.
    uint dirCount = min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS);
    uint dirIndex = 0;
    uint lightIndex = 0;
    ClusterIterator clusterIt = ClusterInit(inputData.normalizedScreenSpaceUV, positionWS, 0);
    [loop] while (true)
    {
        if (dirIndex < dirCount)
        {
            lightIndex = dirIndex;
            dirIndex++;
        }
        else if (ClusterNext(clusterIt, lightIndex))
            lightIndex += URP_FP_DIRECTIONAL_LIGHTS_COUNT;
        else
            break;
        PSXAccumulateAdditionalLight(lightIndex, positionWS, shadowPositionWS, normalWS, viewDirWS, shadowMask, acc);
    }
    #else
    uint pixelLightCount = GetAdditionalLightsCount();
    LIGHT_LOOP_BEGIN(pixelLightCount)
        PSXAccumulateAdditionalLight(lightIndex, positionWS, shadowPositionWS, normalWS, viewDirWS, shadowMask, acc);
    LIGHT_LOOP_END
    #endif
#endif

    return acc;
}

// Snow (_PSX_SNOW) on any material: upward faces, per texel cell.
// PSXWeather (C#) writes the global multiplier: _PSX_SnowParams.x = world snow amount (0 = none),
// w = 1 if the component exists (otherwise 1, snow as configured on the material).
//
// The snow decision is made ONCE per texel cell: the normal is moved to the cell center (PSX_SNAP),
// the dither threshold is the per-cell Bayer matrix, and the brightness breakup is the texel itself.
// So the snow edge is a staircase of texture pixels and does not shimmer with camera motion.
//   coverage = amount x global; 0 = none, 0.5 = faces steeper than ~60 deg clean, 1 = all but undersides;
//   _SnowBreakup: bright texels (bark ridges, plank edges) whiten before dark gaps;
//   _SnowDither: Bayer band width at the edge (0 = hard staircase, 1 = wide dither).
// Cost: ~10 ALU, no texture samples.
float4 _PSX_SnowParams;

half3 PSXApplySnow(half3 albedo, half3 cellNormalWS, float dither, half amount)
{
    float global = _PSX_SnowParams.w > 0.5 ? _PSX_SnowParams.x : 1.0;
    float coverage = saturate(amount * global);
    float luma = dot(LinearToSRGB(saturate(albedo)), float3(0.299, 0.587, 0.114));
    float value = cellNormalWS.y + (luma - 0.5) * _SnowBreakup + (dither - 0.5) * _SnowDither;
    // At coverage = 0 the threshold is unreachable for any normal: no snow at all.
    float threshold = 1.0 + 0.5 * (_SnowBreakup + _SnowDither) - coverage * 2.0;
    return value > threshold ? _SnowColor.rgb : albedo;
}

// Posterization and PS1 clamp of total light. Works on luminance to preserve hue.
// dither = Bayer threshold 0..1 per texel cell, noise = coarse world noise 0..1.
float3 PSXShapeLight(float3 light, float dither, float noise)
{
    UNITY_BRANCH
    if (_LightSteps > 0.0)
    {
        // Steps in gamma space (sqrt ~ gamma 2): linear steps crush everything below 1/(2N) to black.
        // max(..., 0) guards sqrt against negative light; a NaN here becomes a huge Bloom disc.
        float luma = max(max(max(light.r, light.g), light.b), 0.0);
        float level = sqrt(luma) * _LightSteps;
        // Noise jitters step borders so lamp circles become ragged; it fades within the first step
        // so full darkness does not sparkle.
        level += (noise - 0.5) * _LightNoise * saturate(level);
        // Bayer threshold instead of rounding at 0.5: step borders become a checker band _LightDither
        // steps wide. At level = 0 the threshold is < 1, so black stays black.
        float threshold = 0.5 + (dither - 0.5) * _LightDither;
        float stepped = max(floor(level + threshold), 0.0) / _LightSteps;
        light *= (stepped * stepped) / max(luma, 1e-4);
    }

    // PS1 multiplied texture by vertex color saturating at 2.0, so overexposure caps at
    // texture x 2 instead of HDR white. 0 = no clamp.
    UNITY_BRANCH
    if (_LightClamp > 0.0)
        light = min(light, _LightClamp);

    return light;
}

void PSXLitPassFragment(Varyings input, out half4 outColor : SV_Target0)
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

#if defined(_PSXLIGHTING_VERTEX)
    // Remove the affine interpolation weight (see PSXLitPassVertex).
    float invAffineWeight = 1.0 / max(input.vertexAdditional.w, 1e-5);
    input.ambientAndMain *= invAffineWeight;
    input.vertexAdditional.xyz *= invAffineWeight;
    #if defined(_PSX_SPECULAR)
    input.vertexSpecular *= invAffineWeight;
    #endif
#endif

    PSXSphereClipRelative(input.positionRWS, input.positionCS.xy);
    float3 positionWS = input.positionRWS + GetCameraPositionWS();
#if defined(_PSX_ATLAS_UV2) || (defined(_PSX_ATLAS) && defined(_VERTEXCOLOR_ON))
    #if defined(_PSX_ATLAS_UV2)
    PSXAtlasEntry atlas = PSXAtlasFetchIndex(PSXAtlasIndexOf(input.atlasIndex));
    #else
    PSXAtlasEntry atlas = PSXAtlasFetch(input.color.a);
    #endif
    float2 uv = PSXResolveUVStrength(input.uv, input.uvAffine, atlas.affine);
    half4 albedoAlpha = PSXSampleAtlasAlbedo(uv, atlas);
    half snowAmount = atlas.snow;
    half vertexColorStrength = atlas.vertexColor;
#else
    float2 uv = PSXResolveUV(input.uv, input.uvAffine);
    half4 albedoAlpha = PSXSampleAlbedoAlpha(uv);
    half snowAmount = _SnowAmount;
    half vertexColorStrength = _VertexColorStrength;
#endif
    half alpha = AlphaDiscard(albedoAlpha.a, _Cutoff);
#if defined(_PSX_DECAL) && defined(_VERTEXCOLOR_ON)
    // Mesh decal dissolve (SnowPrints): vertex alpha against a per-pixel Bayer threshold (0.03..0.97),
    // so a fading print breaks up in PSX dither steps; alpha 0 hides it completely. Uniform branch.
    UNITY_BRANCH
    if (_DecalVertexAlphaFade > 0.5)
        clip(input.color.a - PSXBayer4(input.positionCS.xy));
#endif
    half3 albedo = albedoAlpha.rgb;

#if defined(LOD_FADE_CROSSFADE)
    LODFadeCrossFade(input.positionCS);
#endif

    // Geometric normal, not normal map: the offset fights geometry self-shadowing.
    // Computed before the light snap, since shadows use their own exact texel grid.
    float3 shadowPositionWS = PSXShadowPositionWS(input.positionRWS, uv, NormalizeNormalPerPixel(input.normalWS));

    // Light at the texel cell center: all smooth lighting inputs move there, so Light Steps and dither
    // follow texture pixels instead of drawing perfect circles on the object.
    PSXLightGrid lightGrid = PSXGetLightGrid(uv);
    float2 lightSnap = lightGrid.dScreen * _LightTexelSnap;
    float3 lightPositionWS = PSX_SNAP(input.positionRWS, lightSnap) + GetCameraPositionWS();
    input.normalWS = PSX_SNAP(input.normalWS, lightSnap);
#if defined(_PSXLIGHTING_VERTEX)
    // Extrapolation at triangle edges can go below zero (negative light produces NaN) and, on
    // silhouettes seen edge-on, far above any vertex value (cells up to 64 px away): white specks.
    // Clamp to the range the vertices themselves can hold.
    input.ambientAndMain = max(PSX_SNAP(input.ambientAndMain, lightSnap), 0.0);
    input.ambientAndMain.a = min(input.ambientAndMain.a, 1.0);
    input.vertexAdditional.xyz = clamp(PSX_SNAP(input.vertexAdditional.xyz, lightSnap), 0.0, _VertexLightClamp);
    #if defined(_PSX_SPECULAR)
    input.vertexSpecular = max(PSX_SNAP(input.vertexSpecular, lightSnap), 0.0);
    #endif
#endif
    input.staticLightmapUV = PSX_SNAP(input.staticLightmapUV, lightSnap);
    float lightDither = PSXBayer4(lightGrid.cell);

#if defined(_PSX_SNOW)
    // Snow before lighting, as surface color, so it gets the same steps, dither and shadows.
    albedo = PSXApplySnow(albedo, NormalizeNormalPerPixel(input.normalWS), lightDither, snowAmount);
#endif

#if defined(_VERTEXCOLOR_ON)
    // ANGRY MESH vegetation stores wind weights in RGB and AO in alpha (_VertexColorAlphaAO).
    // After snow, so vertex AO also darkens snow deep in the canopy. Kit atlas: alpha is the palette index.
    #if defined(_PSX_ATLAS_UV2)
    half3 vertexTint = lerp(input.color.rgb, input.color.aaa, atlas.alphaAO);
    #elif defined(_PSX_ATLAS)
    half3 vertexTint = input.color.rgb;
    #else
    half3 vertexTint = lerp(input.color.rgb, input.color.aaa, _VertexColorAlphaAO);
    #endif
    albedo *= lerp(half3(1.0, 1.0, 1.0), vertexTint, vertexColorStrength);
#endif

    // Noise is only needed for Light Steps; a uniform branch is free.
    float lightNoise = 0.5;
    UNITY_BRANCH
    if (_LightNoise > 0.0 && _LightSteps > 0.0)
    {
        // Object-space noise (meters) so it moves with the train; static batches have identity, i.e. world noise.
        float4x4 o2w = GetObjectToWorldMatrix();
        float3 objScale = float3(length(o2w._m00_m10_m20), length(o2w._m01_m11_m21), length(o2w._m02_m12_m22));
        float3 noisePos = TransformWorldToObject(lightPositionWS) * objScale;
        lightNoise = PSXValueNoise(noisePos / _LightNoiseScale);
    }

    InputData inputData = (InputData)0;
    inputData.positionWS = lightPositionWS;
#if defined(PSX_NORMALMAP)
    half3 normalTS = SampleNormal(uv, true);
    half3 bitangentWS = input.tangentWS.w * cross(input.normalWS, input.tangentWS.xyz);
    inputData.normalWS = NormalizeNormalPerPixel(
        TransformTangentToWorld(normalTS, half3x3(input.tangentWS.xyz, bitangentWS, input.normalWS)));
#else
    inputData.normalWS = NormalizeNormalPerPixel(input.normalWS);
#endif


    inputData.preExposureMultiplier = GetPreExposureMultiplier();

#if defined(_PSX_UNLIT)
    // Glowing object: lighting skipped entirely, color = Base Map x Color.
    float3 color = albedo;
    #if defined(_ALPHAPREMULTIPLY_ON)
    color *= alpha;
    #endif
#else
    inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(lightPositionWS);
    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
#if defined(MAIN_LIGHT_CALCULATE_SHADOWS)
    inputData.shadowCoord = TransformWorldToShadowCoord(shadowPositionWS);
#endif

    half4 shadowMask = half4(1.0, 1.0, 1.0, 1.0);

    AmbientOcclusionFactor aoFactor;
    aoFactor.indirectAmbientOcclusion = 1.0;
    aoFactor.directAmbientOcclusion = 1.0;

    // Ambient
#if defined(LIGHTMAP_ON)
    float3 ambient = SampleLightmap(input.staticLightmapUV, 0, inputData.normalWS);
#else
    float3 ambient = input.ambientAndMain.rgb;
#endif
    ambient *= aoFactor.indirectAmbientOcclusion;

    // Main light. Color is taken per pixel: it already includes cookies and URP height fog attenuation.
    psx_ShadowAtlasSize = _PSX_ShadowAtlasSizes.xy;
    Light mainLight = GetMainLight(inputData.shadowCoord, inputData.positionWS, shadowMask);
    half mainMask = mainLight.shadowAttenuation * mainLight.distanceAttenuation
                  * IMSunShelterMaskSurface(positionWS, NormalizeNormalPerPixel(input.normalWS),
                                            -normalize(input.positionRWS)); // no sun under roofs
#if defined(_PSXLIGHTING_VERTEX)
    half mainDiffuse = input.ambientAndMain.a;
#else
    half mainDiffuse = PSXDiffuse(inputData.normalWS, mainLight.direction);
#endif
    float3 direct = mainLight.color * (mainDiffuse * mainMask);

    // Additional lights
#if defined(_PSXLIGHTING_VERTEX) && !defined(ADDITIONAL_LIGHT_CALCULATE_SHADOWS)
    // Pure Gouraud: no masks, so no per-pixel light loop. The only mode where vertex lighting
    // actually saves pixel work.
    float3 additionalMask = 1.0;
    float3 trainShadow = 0.0;
    direct += input.vertexAdditional.xyz;
#elif defined(_PSXLIGHTING_VERTEX)
    PSXPixelLighting additional = PSXEvaluateAdditionalLights(inputData, shadowPositionWS, shadowMask);
    // Epsilon keeps the ratio near 1 where pixel light vanished but vertex light remains,
    // otherwise polygons at the terminator would go fully black.
    float3 additionalMask = (additional.masked + 1e-4) / (additional.unmasked + 1e-4);
    float3 trainShadow = additional.trainShadow;
    direct += input.vertexAdditional.xyz * additionalMask;
#else
    PSXPixelLighting additional = PSXEvaluateAdditionalLights(inputData, shadowPositionWS, shadowMask);
    float3 trainShadow = additional.trainShadow;
    direct += additional.masked;
#endif

    // Baked interior light
#if !defined(LIGHTMAP_ON)
    UNITY_BRANCH
    if (PSXHasTrainLight())
        direct += max(PSXSampleTrainLight(input.staticLightmapUV) * _TrainBakedScale - trainShadow, 0.0);
#endif
    direct *= aoFactor.directAmbientOcclusion;

    float3 lighting = PSXShapeLight(ambient + direct, lightDither, lightNoise);
    float3 color = albedo * lighting;
    // Like URP Lit with Preserve Specular: only lit diffuse is multiplied by alpha; specular and emission
    // are added fully (blend One), so alpha-0 fire with emission still glows and glass shows highlights.
#if defined(_ALPHAPREMULTIPLY_ON)
    color *= alpha;
#endif

    // Specular
#if defined(_PSX_SPECULAR)
    #if defined(_PSXLIGHTING_VERTEX)
    float3 specular = mainLight.color * (input.vertexSpecular.a * mainMask) + input.vertexSpecular.rgb * additionalMask;
    #else
    float3 specular = mainLight.color * (PSXSpecular(inputData.normalWS, mainLight.direction, inputData.viewDirectionWS) * mainMask)
                    + additional.specular;
    #endif
    color += specular * _SpecColor.rgb * aoFactor.directAmbientOcclusion;
#endif
#endif // _PSX_UNLIT

#if defined(_EMISSION)
    color += SampleEmission(uv, true);
#endif
    color += _GlowColor.rgb;

    color = PSXClipToLdr(ClampExposed(inputData.preExposureMultiplier * BlendDistanceFog(color, input.positionCS)));
    // Multiply is a light filter: alpha pulls toward white (no change). Uses albedo, NOT lit color, like
    // URP AlphaModulate: at night lit albedo is near black and the glass would black out the view.
#if defined(_ALPHAMODULATE_ON)
    color = lerp(float3(1.0, 1.0, 1.0), albedo, alpha);
#endif
#if defined(_SURFACE_TYPE_TRANSPARENT)
    outColor = half4(color, alpha);
#else
    // Opaque alpha carries the Ink Edges foliage marker (0.5 = foliage, 1 = solid); nothing else reads it.
    outColor = half4(color, 1.0 - 0.5 * _InkFoliage);
#endif
}

#endif
