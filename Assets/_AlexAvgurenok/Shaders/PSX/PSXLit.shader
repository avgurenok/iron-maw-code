// PSX styling on top of modern URP lighting (Forward+, shadows, SSAO, Kronnect Volumetric
// Fog/Lights). Lighting model details are in PSXLitForwardPass.hlsl.
//
// target 3.5, not higher: the web build falls back from WebGPU to WebGL2, which is exactly 3.5.
// A 4.5 SubShader is dropped there entirely and every material would become FallbackError.
// URP moves Forward+ to UBOs on GL/WebGL (API_PREFERS_UBO_OVER_SSBO), so 4.5 is not needed.
Shader "IRON MAW/PSX Lit"
{
    Properties
    {
        [Header(Surface)]
        [Enum(Opaque, 0, Transparent, 1)] _Surface("Surface Type", Float) = 0.0
        [Enum(Alpha, 0, Premultiply, 1, Additive, 2, Multiply, 3)] _Blend("Blending Mode (Transparent)", Float) = 0.0
        [IntRange] _QueueOffset("Sorting Priority", Range(-50, 50)) = 0.0
        // Computed by PSXLitShaderGUI from _Surface/_Blend; do not edit by hand.
        [HideInInspector] _SrcBlend("__src", Float) = 1.0
        [HideInInspector] _DstBlend("__dst", Float) = 0.0
        [HideInInspector] _SrcBlendAlpha("__srcA", Float) = 1.0
        [HideInInspector] _DstBlendAlpha("__dstA", Float) = 0.0
        [HideInInspector] _ZWrite("__zw", Float) = 1.0
        // "Do not distort with black hole lens" stencil bit (0 or 4 = bit 2 of URP user bits [0,3];
        // bit 3 is taken by HeldItemOverlay). Set by the IRON MAW/Black Hole material inspector.
        [HideInInspector] _BlackHoleStencil("__bh", Float) = 0.0
        // Altar well holes: Cut skips pixels where GroundHoleMask set stencil bit 1 (value 2). Only for the
        // surfaces a well shaft crosses: land ground, coast bank, lake ice. Always = 8, Equal = 3.
        [Enum(Off, 8, Cut, 3)] _GroundHoleComp("Ground Holes (altar wells)", Float) = 8.0
        [MainTexture] _BaseMap("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor("Base Color", Color) = (1, 1, 1, 1)
        // Glowing object: Base Map x Color with no lighting (darkness, shadows, SSAO ignored).
        // Fog, snow, vertex color and decals still apply.
        [Toggle(_PSX_UNLIT)] _Unlit("Unlit (glow with Base Map x Color)", Float) = 0.0
        [Toggle(_ALPHATEST_ON)] _AlphaClip("Alpha Clip", Float) = 0.0
        _Cutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
        // Foliage marker for the Ink Edges pass (written to the opaque alpha): leaf-on-leaf lines are dropped,
        // only the outer contour against non-foliage stays. Set by WinterPackBuilder / ForestAtlasBuilder.
        [Toggle] _InkFoliage("Ink: foliage (thin outlines)", Float) = 0.0
        // For decal atlases with garbage in transparent pixels: color and clip use only visible mip 0
        // texels, so no white specks at grazing angles. See SampleBaseMap in PSXLitInput.
        [Toggle(_PSX_DECAL)] _DecalMode("Decal (clean clip under grazing angles)", Float) = 0.0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull("Cull", Float) = 2.0
        [Toggle(_VERTEXCOLOR_ON)] _UseVertexColor("Multiply by Vertex Color (Blender paint / baked AO)", Float) = 0.0
        _VertexColorStrength("Vertex Color Strength", Range(0.0, 1.0)) = 1.0
        // ANGRY MESH vegetation: vertex RGB holds wind weights, AO is in alpha.
        [ToggleUI] _VertexColorAlphaAO("Vertex Color: Alpha as AO (vegetation)", Float) = 0.0
        // Decal + Vertex Color: vertex alpha dissolves the decal in screen Bayer steps (SnowPrints fade). No keyword.
        [ToggleUI] _DecalVertexAlphaFade("Decal: Vertex Alpha Dissolve (footprints)", Float) = 0.0
        // Kit atlas (one material for many surfaces): vertex alpha = palette entry (0..255); the entry picks the
        // array slice, tint, snow amount, vertex color strength and affine strength. Needs Multiply by Vertex Color.
        // Base Map only sets the texel grid (same size as the slices). Built by KitAtlasBuilder.
        [Toggle(_PSX_ATLAS)] _AtlasEnabled("Kit Atlas (array + palette by vertex alpha)", Float) = 0.0
        [NoScaleOffset] _AtlasArray("Atlas Array", 2DArray) = "" {}
        [NoScaleOffset] _AtlasPalette("Atlas Palette (256x2, point)", 2D) = "black" {}
        // Forest atlas: the entry index is Mesh.uv3.x (vertex alpha = AO and RGB = wind stay free); the palette (256x4) also
        // holds wind shape and the alpha-as-AO flag per entry. Replaces the per-material Wind/AO values. Built by ForestAtlasBuilder.
        [Toggle(_PSX_ATLAS_UV2)] _AtlasUV2("Forest Atlas (palette index in Mesh.uv3.x)", Float) = 0.0

        [Toggle(_NORMALMAP)] _UseNormalMap("Normal Map (Pixel lighting only)", Float) = 0.0
        [Normal][NoScaleOffset] _BumpMap("Normal Map", 2D) = "bump" {}
        _BumpScale("Normal Scale", Float) = 1.0

        [Header(Emission)]
        [Toggle(_EMISSION)] _EmissionEnabled("Emission", Float) = 0.0
        [HDR] _EmissionColor("Emission Color", Color) = (0, 0, 0, 1)
        [NoScaleOffset] _EmissionMap("Emission Map", 2D) = "white" {}
        _GlowColor("Glow Color (flat, no keyword)", Color) = (0, 0, 0, 0)

        [Header(PSX Lighting)]
        [KeywordEnum(Vertex, Pixel)] _PSXLighting("Lighting (Vertex = Gouraud + pixel shadows)", Float) = 0.0
        _WrapLighting("Wrap (soft terminator)", Range(0.0, 1.0)) = 0.0
        _LightSteps("Light Steps, gamma-spaced (0 = smooth)", Range(0.0, 16.0)) = 6.0
        _LightTexelSnap("Light Texel Snap (light steps follow Base Map pixels)", Range(0.0, 1.0)) = 1.0
        _LightDither("Light Step Dither (per texel, 1 = full ramp)", Range(0.0, 1.0)) = 0.6
        _LightNoise("Light Step Noise (band wobble, in steps)", Range(0.0, 2.0)) = 0.6
        _LightNoiseScale("Light Noise Size, m", Range(0.05, 4.0)) = 0.5
        _VertexLightClamp("Vertex Light Saturation (Vertex mode)", Range(0.25, 8.0)) = 2.0
        _LightClamp("Final Light Clamp (0 = off)", Range(0.0, 8.0)) = 0.0
        // Per-material multiplier on the baked train lightmap (lamp cages next to the bulb blow out).
        _TrainBakedScale("Baked Train Light Scale", Range(0.0, 1.0)) = 1.0
        [ToggleOff(_RECEIVE_SHADOWS_OFF)] _ReceiveShadows("Receive Shadows", Float) = 1.0
        // No keyword: SyncKeywords disables the ShadowCaster pass (also off for Unlit).
        [ToggleUI] _CastShadows("Cast Shadows", Float) = 1.0
        [Toggle(_PSX_SPECULAR)] _SpecularEnabled("Specular (Blinn-Phong)", Float) = 0.0
        _SpecColor("Specular Color", Color) = (0.2, 0.2, 0.2, 1)
        _Shininess("Shininess", Range(1.0, 128.0)) = 16.0

        // Snow on upward faces, per texel cell (see PSXApplySnow in ForwardPass).
        // Global amount comes from the PSXWeather component.
        [Header(Snow)]
        [Toggle(_PSX_SNOW)] _SnowEnabled("Snow (top faces, per texel)", Float) = 0.0
        _SnowColor("Snow Color", Color) = (0.86, 0.88, 0.92, 1)
        _SnowAmount("Snow Amount (x PSXWeather)", Range(0.0, 1.0)) = 0.5
        _SnowBreakup("Snow Breakup (bright texels first)", Range(0.0, 1.0)) = 0.6
        _SnowDither("Snow Edge Dither", Range(0.0, 1.0)) = 0.25

        // ANGRY MESH wind: vertex color R = trunk bend, B = leaf flutter. Strength, speed and
        // direction come from the PSXWeather component (world-wide).
        [Header(Wind)]
        [Toggle(_PSX_WIND)] _WindEnabled("Wind (vertex color R = trunk, B = leaves)", Float) = 0.0
        _WindTrunk("Trunk Amplitude", Range(0.0, 3.0)) = 1.0
        _WindTrunkStiffness("Trunk Stiffness", Range(1.0, 3.0)) = 2.0
        _WindLeaf("Leaf Amplitude", Range(0.0, 3.0)) = 1.0
        _WindLeafSpeed("Leaf Speed", Range(0.0, 10.0)) = 2.0
        _WindLeafScale("Leaf Wave Scale", Range(0.0, 30.0)) = 15.0

        // Generated cables (PowerLineWires): never thinner than N screen pixels, else a 0.2 m wire a few
        // hundred meters away breaks into dashes. Needs radial normals and the wire radius in uv.y.
        [Header(Wire)]
        [Toggle(_PSX_WIRE)] _WireEnabled("Wire (min screen width; radius in uv.y)", Float) = 0.0
        _WireMinPixels("Wire Min Width, px", Range(0.5, 4.0)) = 1.0

        [Header(PSX Shadows)]
        _ShadowTexelSnap("Shadow Texel Snap (edges follow Base Map pixels)", Range(0.0, 1.0)) = 1.0
        _ShadowNormalOffset("Shadow Normal Offset, m (against self-shadow spikes)", Range(0.0, 0.2)) = 0.05

        [Header(PSX Geometry and Texture)]
        _SnapStrength("Vertex Snapping (x global)", Range(0.0, 1.0)) = 1.0
        _AffineStrength("Affine Texture Warp", Range(0.0, 1.0)) = 1.0
        _AffineMaxTexels("Affine Max Warp (texels)", Range(0.0, 64.0)) = 8.0
        _AffineLighting("Affine Gouraud (Vertex mode)", Range(0.0, 1.0)) = 1.0
        _TextureColorBits("Texture Color Bits (5 = PS1, 0 = off)", Range(0.0, 8.0)) = 5.0

        // Depth bias toward the camera for mesh decals (an atlas quad a few mm above a wall). A mm gap
        // is not enough: decal and wall vertices snap to the screen grid independently and slide apart,
        // which at grazing angles is centimeters of depth. Factor is the slope part, Units the constant.
        // Applied in every pass that writes screen depth (Forward compares against the depth prepass);
        // ShadowCaster has no bias, shadows use undistorted geometry.
        [Header(Depth Offset (mesh decals))]
        _DepthOffsetFactor("Depth Offset Factor (slope, negative = closer)", Range(-16.0, 0.0)) = 0.0
        _DepthOffsetUnits("Depth Offset Units (negative = closer)", Range(-64.0, 0.0)) = 0.0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }
        LOD 300

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            Blend [_SrcBlend][_DstBlend], [_SrcBlendAlpha][_DstBlendAlpha]
            ZWrite [_ZWrite]
            Cull [_Cull]
            Offset [_DepthOffsetFactor], [_DepthOffsetUnits]

            // Always write the bit (Ref 0 clears it), otherwise a normal object drawn over an
            // excluded one would inherit its mask flag. Ref never has bit 1, so Cut (Equal) passes where it is clear.
            Stencil
            {
                Ref [_BlackHoleStencil]
                ReadMask 2
                WriteMask 4
                Comp [_GroundHoleComp]
                Pass Replace
            }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex PSXLitPassVertex
            #pragma fragment PSXLitPassFragment

            // Material
            #pragma shader_feature_local _PSXLIGHTING_VERTEX _PSXLIGHTING_PIXEL
            #pragma shader_feature_local _PSX_SPECULAR
            #pragma shader_feature_local _VERTEXCOLOR_ON
            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local _RECEIVE_SHADOWS_OFF
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _PSX_DECAL
            #pragma shader_feature_local_fragment _EMISSION
            #pragma shader_feature_local_fragment _SURFACE_TYPE_TRANSPARENT
            #pragma shader_feature_local_fragment _ _ALPHAPREMULTIPLY_ON _ALPHAMODULATE_ON
            #pragma shader_feature_local_fragment _PSX_SNOW
            #pragma shader_feature_local _PSX_UNLIT
            #pragma shader_feature_local_fragment _PSX_ATLAS
            #pragma shader_feature_local _PSX_ATLAS_UV2
            #pragma shader_feature_local_vertex _PSX_WIND
            #pragma shader_feature_local_vertex _PSX_WIRE

            // URP
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            // Keyword from RealtimeLights.hlsl (URP asset setting; URP strips the variant when disabled).
            #pragma multi_compile _ _LIGHT_FALLOFF_QUADRATIC
            #pragma multi_compile _ _EXPOSURE
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            // Unity
            // No LIGHTMAP_ON: the game has no Unity-baked lightmaps (train light is TrainBakedLight via unity_LightmapST);
            // Graphics Settings keep plain lightmap variants, so the pragma doubled every forward variant.
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing

            #include "PSXLitInput.hlsl"
            #include "PSXLitForwardPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex PSXShadowPassVertex
            #pragma fragment PSXShadowPassFragment

            #pragma shader_feature_local _ALPHATEST_ON
            #pragma shader_feature_local_fragment _PSX_DECAL
            #pragma shader_feature_local_vertex _PSX_WIND
            #pragma shader_feature_local _PSX_ATLAS_UV2
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            // Shadows use undistorted geometry: vertex snapping in the shadow map would make shadow
            // edges shimmer on any camera move. Wind is still applied.
            #include "PSXLitInput.hlsl"
            #include "PSXLitShadowPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            ZWrite On
            ColorMask R
            Cull [_Cull]
            Offset [_DepthOffsetFactor], [_DepthOffsetUnits]
            Stencil { Ref 0 ReadMask 2 Comp [_GroundHoleComp] }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex PSXDepthVertex
            #pragma fragment PSXDepthOnlyFragment

            #pragma shader_feature_local _ALPHATEST_ON
            #pragma shader_feature_local_fragment _PSX_DECAL
            #pragma shader_feature_local_vertex _PSX_WIND
            #pragma shader_feature_local_vertex _PSX_WIRE
            #pragma shader_feature_local _PSX_ATLAS_UV2
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing

            #include "PSXLitInput.hlsl"
            #include "PSXLitDepthPasses.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            ZWrite On
            Cull [_Cull]
            Offset [_DepthOffsetFactor], [_DepthOffsetUnits]
            Stencil { Ref 0 ReadMask 2 Comp [_GroundHoleComp] }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex PSXDepthVertex
            #pragma fragment PSXDepthNormalsFragment

            #pragma shader_feature_local _ALPHATEST_ON
            #pragma shader_feature_local_fragment _PSX_DECAL
            #pragma shader_feature_local_vertex _PSX_WIND
            #pragma shader_feature_local_vertex _PSX_WIRE
            #pragma shader_feature_local _PSX_ATLAS_UV2
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile_instancing

            #define PSX_DEPTH_NORMALS 1
            #include "PSXLitInput.hlsl"
            #include "PSXLitDepthPasses.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "Meta"
            Tags { "LightMode" = "Meta" }

            Cull Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex PSXVertexMeta
            #pragma fragment PSXFragmentMeta

            #pragma shader_feature EDITOR_VISUALIZATION
            #pragma shader_feature_local_fragment _PSX_ATLAS
            #define _EMISSION 1

            #include "PSXLitInput.hlsl"
            #include "PSXLitMetaPass.hlsl"
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
    CustomEditor "Avgurenok.Editor.PSXLitShaderGUI"
}
