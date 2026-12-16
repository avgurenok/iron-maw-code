// Falling snow drawn by PSXSnowfall (C#): a GPU-wrapped field of camera-facing flakes that swap
// between two textures. Details in PSXSnowfallPass.hlsl. Not for regular meshes or Particle Systems.
//
// target 3.5 for the same reason as PSX Lit (WebGL2).
Shader "IRON MAW/PSX Snowfall"
{
    Properties
    {
        [Header(Flake)]
        [MainTexture][NoScaleOffset] _BaseMap("Frame A", 2D) = "white" {}
        [NoScaleOffset] _BaseMap2("Frame B", 2D) = "white" {}
        [MainColor][HDR] _BaseColor("Color", Color) = (1, 1, 1, 1)
        _Cutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5

        [Header(Lighting per flake no shadows)]
        _LightClamp("Light Saturation", Range(0.25, 8.0)) = 1.5

        [Header(Size and Fade)]
        _MinPixels("Min Size, pixels", Range(0.5, 4.0)) = 1.5
        // Smaller flakes ignore texture alpha: a minified 16 px sprite would flicker between texels.
        _SolidBelowPixels("Solid Below, pixels", Range(0.0, 8.0)) = 3.0
        _FadeStart("Edge Fade Start (fraction of half box)", Range(0.0, 0.95)) = 0.6

        [Header(PSX)]
        _SnapStrength("Vertex Snapping (x global)", Range(0.0, 1.0)) = 1.0
        _TextureColorBits("Texture Color Bits (5 = PS1, 0 = off)", Range(0.0, 8.0)) = 5.0
    }

    SubShader
    {
        Tags
        {
            "Queue" = "AlphaTest"
            "RenderType" = "TransparentCutout"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            Cull Off
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex PSXSnowfallVertex
            #pragma fragment PSXSnowfallFragment

            #pragma multi_compile_vertex _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_vertex _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_vertex _ _LIGHT_FALLOFF_QUADRATIC
            #pragma multi_compile_fragment _ _EXPOSURE
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #define SNOW_FORWARD_PASS
            #include "PSXSnowfallPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            Cull Off
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex PSXSnowfallVertex
            #pragma fragment PSXSnowfallDepthFragment
            #include "PSXSnowfallPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            Cull Off
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex PSXSnowfallVertex
            #pragma fragment PSXSnowfallDepthFragment
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT

            #define SNOW_DEPTH_NORMALS_PASS
            #include "PSXSnowfallPass.hlsl"
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
