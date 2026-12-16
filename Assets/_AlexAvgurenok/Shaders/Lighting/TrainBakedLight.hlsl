#ifndef IRONMAW_TRAIN_BAKED_LIGHT_INCLUDED
#define IRONMAW_TRAIN_BAKED_LIGHT_INCLUDED

// Baked train interior light.
//
// Interior lamps are baked into a separate lightmap (IRON MAW/Train/Bake Interior Light), and
// TrainBakedLight (C#) sets it as a global texture and puts each train renderer's scale/offset into
// the built-in per-draw Renderer.lightmapScaleOffset (unity_LightmapST) with x NEGATED as the "baked"
// flag. No MaterialPropertyBlock, so the train stays SRP Batcher compatible.
// Not the stock LIGHTMAP_ON: the train moves through a procedural world without its own LightingData,
// and the stock lightmap would replace ambient (SH), so the exterior would lose world light. Here
// the lightmap is ADDED to lighting and ambient stays.
//
// On a baked renderer the realtime interior lamps (InteriorLightVolumes) no longer contribute; they
// remain for interior guests (players, items) and their shadows: lamp shadow is subtracted from the
// baked light (see PSXAccumulateAdditionalLight).
//
// Only valid without LIGHTMAP_ON: unrelated renderers keep the default unity_LightmapST (1,1,0,0).

TEXTURE2D(_PSX_TrainLightmap);
SAMPLER(sampler_PSX_TrainLightmap);
bool PSXHasTrainLight()
{
    return unity_LightmapST.x < 0.0; // (-scale.x, scale.y, offset)
}

float2 PSXTrainLightmapUV(float2 uv2)
{
    return uv2 * float2(-unity_LightmapST.x, unity_LightmapST.y) + unity_LightmapST.zw;
}

float3 PSXSampleTrainLight(float2 lightmapUV)
{
    // No mips: the lightmap is coarse anyway, and LOD 0 can be sampled inside a branch.
    return SAMPLE_TEXTURE2D_LOD(_PSX_TrainLightmap, sampler_PSX_TrainLightmap, lightmapUV, 0).rgb;
}

#endif
