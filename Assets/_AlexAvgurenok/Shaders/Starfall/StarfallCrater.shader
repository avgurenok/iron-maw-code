// Starfall crater: a flat procedural disc (vertex color = scorched center, pale thrown-out rim, alpha fades to the
// snow). Alpha blended after the volumetric fog by FogPierceRendererFeature (LightMode FogPierce, event 502), so the
// glow reads through night fog; it renders only inside the near-tier far plane anyway.
Shader "IRON MAW/Starfall Crater"
{
    Properties
    {
        _Color ("Tint", Color) = (1, 1, 1, 1)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-20" "RenderType"="Transparent" "IgnoreProjector"="True" }

        Pass
        {
            Name "StarfallCrater"
            Tags { "LightMode"="FogPierce" }
            ZWrite Off ZTest LEqual Cull Back
            Offset -2, -2
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
            };

            Varyings Vert(Attributes v)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.color = v.color * _Color;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                // A Bayer-free stepped alpha: 4 levels, so the fade reads as PSX bands, not a smooth decal.
                half a = floor(i.color.a * 4.0 + 0.5) / 4.0;
                clip(a - 0.01);
                return half4(i.color.rgb, a);
            }
            ENDHLSL
        }
    }
}
