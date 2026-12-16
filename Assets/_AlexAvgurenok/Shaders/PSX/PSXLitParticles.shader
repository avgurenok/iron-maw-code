// PSX Lit style particles: smoke, steam, snow, sparks, fire, blood. One transparent pass, all lighting
// per vertex; details and what was intentionally dropped are in PSXLitParticlesPass.hlsl.
//
// target 3.5 for the same reason as PSX Lit (WebGL2).
Shader "IRON MAW/PSX Lit Particles"
{
    Properties
    {
        [Header(Surface)]
        // Alpha = smoke, steam, snow; Additive = sparks, fire, embers; Multiply = dirt, blood on glass.
        [Enum(Alpha, 0, Additive, 1, Multiply, 2)] _Blend("Blending Mode", Float) = 0.0
        [IntRange] _QueueOffset("Sorting Priority", Range(-50, 50)) = 0.0
        // Computed by PSXLitParticlesShaderGUI from _Blend; do not edit by hand.
        [HideInInspector] _SrcBlend("__src", Float) = 1.0
        [HideInInspector] _DstBlend("__dst", Float) = 10.0
        [HideInInspector] _SrcBlendAlpha("__srcA", Float) = 1.0
        [HideInInspector] _DstBlendAlpha("__dstA", Float) = 10.0
        [MainTexture] _BaseMap("Base Map", 2D) = "white" {}
        // HDR: an Unlit glowing particle can go above 1 so sparks read at night.
        [MainColor][HDR] _BaseColor("Base Color", Color) = (1, 1, 1, 1)
        // Glowing particle: Base Map x Color x particle color with no lighting. Fog still applies.
        [Toggle(_PSX_UNLIT)] _Unlit("Unlit (glow: sparks, fire, embers)", Float) = 0.0
        [Toggle(_ALPHATEST_ON)] _AlphaClip("Alpha Clip", Float) = 0.0
        _Cutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
        [Enum(UnityEngine.Rendering.CullMode)] _Cull("Cull", Float) = 0.0

        [Header(Lighting per vertex no shadows)]
        _LightDirectionality("Directionality (0 = volume, 1 = half-Lambert)", Range(0.0, 1.0)) = 0.0
        _LightClamp("Light Saturation", Range(0.25, 8.0)) = 2.0

        [Header(Fading)]
        // Requires Depth Texture in the URP asset (enabled in Web_RPAsset). +1 depth sample per pixel.
        [Toggle(_SOFTPARTICLES_ON)] _SoftParticlesEnabled("Soft Particles (fade into geometry)", Float) = 0.0
        _SoftParticlesDistance("Soft Particles Distance, m", Range(0.01, 3.0)) = 0.5
        // Per vertex, free. Far <= Near disables it.
        _CameraFadeNear("Camera Fade Near, m (invisible closer)", Range(0.0, 10.0)) = 0.0
        _CameraFadeFar("Camera Fade Far, m (opaque farther)", Range(0.0, 20.0)) = 0.0

        [Header(Volumetric fog)]
        // Alpha blending only. Where the particle is denser than this, volumetric fog (light beams) BEHIND it is drawn
        // before the particle and only the fog in FRONT of it after. 0 = off: beams behind are drawn over it.
        // Low = soft edge: the fringe below it gets all the fog on top, so a high value outlines the smoke.
        _FogSplitCutoff("Fog Split Alpha (hides beams behind, 0 = off)", Range(0.0, 1.0)) = 0.1

        [Header(PSX)]
        _SnapStrength("Vertex Snapping (x global)", Range(0.0, 1.0)) = 1.0
        _TextureColorBits("Texture Color Bits (5 = PS1, 0 = off)", Range(0.0, 8.0)) = 5.0
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
            "PreviewType" = "Plane"
        }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            Blend [_SrcBlend][_DstBlend], [_SrcBlendAlpha][_DstBlendAlpha]
            ZWrite Off
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex PSXParticlesVertex
            #pragma fragment PSXParticlesFragment

            // Material
            #pragma shader_feature_local _PSX_UNLIT
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _SOFTPARTICLES_ON
            #pragma shader_feature_local_fragment _ _PSX_ADDITIVE _ALPHAMODULATE_ON

            // URP. Lighting is per vertex only, so light keywords are vertex-only.
            #pragma multi_compile_vertex _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_vertex _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_vertex _ _LIGHT_FALLOFF_QUADRATIC
            #pragma multi_compile_fragment _ _EXPOSURE
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #include "PSXLitParticlesPass.hlsl"
            ENDHLSL
        }

        // Volumetric fog split depth. Volumetric Fog 2 depth peeling draws this LightMode into its custom depth
        // (DepthRenderPrePassFeature, patched to this tag only): fog behind the nearest dense particle is composited
        // before the transparents, the fog in front of it after them. Without it the fog, composited after all
        // transparents up to the opaque depth, laid the headlight beam behind the Carrier smoke over the smoke.
        // Enabled per material by PSXLitParticlesShaderGUI (Alpha blending, _FogSplitCutoff > 0).
        Pass
        {
            Name "FogSplitDepth"
            Tags { "LightMode" = "FogSplitDepth" }

            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex PSXParticlesFogSplitVertex
            #pragma fragment PSXParticlesFogSplitFragment

            // Depth only: no lighting code, no normal stream.
            #define _PSX_UNLIT
            #include "PSXLitParticlesPass.hlsl"
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
    CustomEditor "Avgurenok.Editor.PSXLitParticlesShaderGUI"
}
