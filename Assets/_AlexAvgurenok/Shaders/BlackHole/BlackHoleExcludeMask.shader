// "Do not distort" mask for IRON MAW/Black Hole. Fullscreen triangle with a stencil test:
// writes 1 where an opaque object set bit 2 (PSX Lit, _BlackHoleStencil = 4). Shaders cannot
// read stencil on WebGL, so it is converted into a texture the lens can sample anywhere.
Shader "Hidden/IRON MAW/Black Hole Exclude Mask"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "ExcludeMask"

            ZWrite Off
            ZTest Always
            Cull Off
            Blend Off

            Stencil
            {
                Ref 4
                ReadMask 4
                Comp Equal
            }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            half4 Frag(Varyings input) : SV_Target
            {
                return half4(1.0, 1.0, 1.0, 1.0);
            }
            ENDHLSL
        }

        // Distant marker (pass 1): a small black pyramid-shaped triangle at the black hole's projected centre, so the hole
        // stays visible past the far plane where its mesh is culled. Drawn by BlackHoleDistortionFeature,
        // 3 procedural vertices per hole, no mesh. Depth-tested manually against the scene depth.
        Pass
        {
            Name "Marker"

            ZWrite Off
            ZTest Always
            Cull Off
            Blend Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex MarkerVert
            #pragma fragment MarkerFrag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            // xyz = centre (world), w = radius (m); 
            float4 _MarkerCenterRadius;
            float2 _MarkerHalfSize; // pyramid half width/height, pixels

            struct MarkerVaryings
            {
                float4 positionCS : SV_POSITION;
                float4 screenPos  : TEXCOORD0;
                float2 depthInfo  : TEXCOORD1; // x = centre eye depth, y = radius
            };

            MarkerVaryings MarkerVert(uint id : SV_VertexID)
            {
                // Pyramid silhouette: apex up, base down.
                static const float2 corners[3] = { float2(0, 1), float2(-1, -1), float2(1, -1) };

                MarkerVaryings output = (MarkerVaryings)0;
                float4 centerCS = TransformWorldToHClip(_MarkerCenterRadius.xyz);
                // Behind the camera: degenerate position, not rasterized.
                if (centerCS.w <= _ProjectionParams.y)
                {
                    output.positionCS = float4(0.0, 0.0, -1.0, 1.0);
                    return output;
                }

                float2 ndc = centerCS.xy / centerCS.w + corners[id] * float2(1.0, _ProjectionParams.x) * _MarkerHalfSize * 2.0 / _ScaledScreenParams.xy;
                output.positionCS = float4(ndc, 0.5, 1.0);
                output.screenPos = ComputeScreenPos(output.positionCS);
                output.depthInfo = float2(centerCS.w, _MarkerCenterRadius.w);
                return output;
            }

            half4 MarkerFrag(MarkerVaryings input) : SV_Target
            {
                float2 uv = input.screenPos.xy / input.screenPos.w;
                float rawDepth = SampleSceneDepth(uv);
            #if UNITY_REVERSED_Z
                bool nothingRendered = rawDepth <= 1e-6;
            #else
                bool nothingRendered = rawDepth >= 1.0 - 1e-6;
            #endif
                // Anything nearer than the hole's front (centre minus radius) hides it.
                float sceneDepth = nothingRendered ? 1e9 : LinearEyeDepth(rawDepth, _ZBufferParams);
                if (sceneDepth < input.depthInfo.x - input.depthInfo.y) discard;
                return half4(0.0, 0.0, 0.0, 1.0);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
