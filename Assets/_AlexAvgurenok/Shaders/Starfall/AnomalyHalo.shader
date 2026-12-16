// Soft "holy" halo around an anomalous Remnant: a camera-facing quad (Unity Quad, +-0.5) centered on the item,
// object scale = diameter, pushed a little toward the camera so its core lays a faint glow over the item itself.
// Additive, unlit: it lights nothing around it (the locomotive Belly stays dark). Same cursed-light language as
// the Starfall trail: posterized bands with a whole-pixel wobble, plus faint slow rays and a thin ring.
// Fades out close to the camera (a carried item never floods the view) and far away.
Shader "IRON MAW/Anomaly Halo"
{
    Properties
    {
        _Color ("Color", Color) = (1, 1, 1, 1)
        _Intensity ("Intensity", Float) = 0.35
        _Toward ("Toward Camera (x diameter)", Float) = 0.3
        _Levels ("Posterize Levels", Float) = 4
        _Wobble ("Pixel Wobble", Float) = 1
        _Rays ("Ray Count", Float) = 9
        _RayDepth ("Ray Depth", Range(0, 1)) = 0.35
        _Ring ("Ring Strength", Range(0, 1)) = 0.35
        _BreathHz ("Breath Hz", Float) = 0.5
        _Fade ("Fade: near in, near full, far full, far out (m)", Vector) = (1.2, 3.5, 35, 55)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }

        Pass
        {
            Name "AnomalyHalo"
            Tags { "LightMode"="UniversalForward" }
            ZWrite Off ZTest LEqual Cull Off
            Blend One One

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float _Intensity;
                float _Toward;
                float _Levels;
                float _Wobble;
                float _Rays;
                float _RayDepth;
                float _Ring;
                float _BreathHz;
                float4 _Fade;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float fade : TEXCOORD1;
            };

            Varyings Vert(Attributes v)
            {
                Varyings o;
                float3 center = TransformObjectToWorld(float3(0, 0, 0));
                float size = length(GetObjectToWorldMatrix()._m00_m10_m20);
                float3 toCam = _WorldSpaceCameraPos - center;
                float d = length(toCam);
                float3 right = UNITY_MATRIX_V[0].xyz;
                float3 up = UNITY_MATRIX_V[1].xyz;
                // Never push past the camera's near side of the item.
                float push = min(size * _Toward, max(0.0, d - 0.3));
                float3 world = center + toCam / max(d, 1e-4) * push + (right * v.positionOS.x + up * v.positionOS.y) * size;
                o.positionCS = TransformWorldToHClip(world);
                o.uv = v.uv;
                float nearFade = smoothstep(_Fade.x, _Fade.y, d);
                float farFade = 1.0 - smoothstep(_Fade.z, _Fade.w, d);
                float phase = dot(center, float3(0.37, 0.11, 0.53));
                float breath = 0.82 + 0.18 * sin(_Time.y * _BreathHz * 6.2831853 + phase);
                o.fade = nearFade * farFade * breath;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float2 p = i.uv * 2.0 - 1.0;
                float2 pixel = floor(i.positionCS.xy);
                float wobble = round(sin(pixel.y * 0.37 + _Time.y * 6.0) * _Wobble) * 0.06;
                float r = length(p) + wobble;
                // Wide soft body (posterize kills a steep tail), the band edge sits well outside the item.
                float glow = pow(saturate(1.0 - r), 1.5);
                // Faint slow rays in the outer part only: the "holy" read without a sunburst.
                float a = atan2(p.y, p.x);
                float rays = 0.5 + 0.5 * sin(a * _Rays + _Time.y * 0.35);
                glow *= lerp(1.0, lerp(1.0 - _RayDepth, 1.0, rays), saturate(r * 1.6));
                float ring = saturate(1.0 - abs(r - 0.66) / 0.07) * _Ring;
                glow = max(glow, ring * (1.0 - glow));
                glow = floor(glow * _Levels + 0.5) / max(1.0, _Levels);
                half3 rgb = _Color.rgb * (_Intensity * glow * i.fade);
                return half4(min(rgb, 1.0), 1.0);
            }
            ENDHLSL
        }
    }
}
