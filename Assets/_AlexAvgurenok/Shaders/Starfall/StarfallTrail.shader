// Starfall streak and light column (LineRenderer, world space, vertex color = gradient along the line).
// Additive, unlit, drawn after the volumetric fog by FogPierceRendererFeature (LightMode FogPierce, event 502; the fog
// composites after all transparents, so a queue alone no longer escapes it): reads through fog and cab glass.
// Points beyond _ProjectRadius are pulled onto a sphere of that radius around the camera, direction and angular
// size kept: the game camera's far plane is 115 m, the falls land ~150-420 m out.
// The core is posterized across the width with a whole-pixel wobble in screen space, the anomaly outline's
// "floating" language, so it reads as the same cursed light.
Shader "IRON MAW/Starfall Trail"
{
    Properties
    {
        _Color ("Color", Color) = (1, 1, 1, 1)
        _ProjectRadius ("Project Radius (m)", Float) = 100
        _Levels ("Posterize Levels", Float) = 4
        _Wobble ("Pixel Wobble", Float) = 1
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+200" "RenderType"="Transparent" "IgnoreProjector"="True" }

        Pass
        {
            Name "StarfallTrail"
            Tags { "LightMode"="FogPierce" }
            ZWrite Off ZTest LEqual Cull Off
            Blend One One

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float _ProjectRadius;
                float _Levels;
                float _Wobble;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            Varyings Vert(Attributes v)
            {
                Varyings o;
                float3 world = TransformObjectToWorld(v.positionOS.xyz);
                float3 toPoint = world - _WorldSpaceCameraPos;
                float d = length(toPoint);
                if (d > _ProjectRadius) world = _WorldSpaceCameraPos + toPoint * (_ProjectRadius / d);
                o.positionCS = TransformWorldToHClip(world);
                o.color = v.color;
                o.uv = v.uv;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                // Across the width: bright core, soft edges; a whole-pixel wobble shifts the bands.
                float2 pixel = floor(i.positionCS.xy);
                float wobble = round(sin(pixel.y * 0.37 + _Time.y * 9.0) * _Wobble) * 0.08;
                float across = 1.0 - saturate(abs(i.uv.y * 2.0 - 1.0) + wobble);
                across = floor(across * _Levels + 0.5) / max(1.0, _Levels);
                // Edge pixels keep a third of the glow: a line a few pixels wide must never posterize to nothing.
                half3 rgb = i.color.rgb * _Color.rgb * lerp(0.35, 1.0, across) * i.color.a * _Color.a;
                return half4(min(rgb, 1.0), 1.0);
            }
            ENDHLSL
        }
    }
}
