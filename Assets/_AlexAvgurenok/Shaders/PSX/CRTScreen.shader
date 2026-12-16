// Mid-century CRT face for in-world screens (AltarRateScreen). _MainTex is a tiny point-sampled text mask
// (R = lit pixel) drawn on the CPU with the paper pixel font; the curved glass comes from the mesh.
// Look: phosphor glyphs with a soft halo, dark glass with a faint raster, scanlines per text pixel row,
// corner vignette, a slow rolling bright band and a small flicker. Unlit, opaque, fogged like the scene.
Shader "IRON MAW/CRT Screen"
{
    Properties
    {
        [NoScaleOffset] _MainTex("Text Mask", 2D) = "black" {}
        [HDR] _PhosphorColor("Phosphor", Color) = (0.55, 1.6, 0.75, 1)
        _GlassColor("Glass", Color) = (0.02, 0.05, 0.035, 1)
        _GlowStrength("Halo Strength", Range(0, 2)) = 0.6
        _ScanlinesPerPixel("Scanlines per Text Pixel", Range(1, 4)) = 2
        _ScanlineDepth("Scanline Darkening", Range(0, 1)) = 0.45
        _Vignette("Vignette", Range(0, 2)) = 0.9
        _RollSpeed("Rolling Band Speed", Range(0, 1)) = 0.12
        _RollStrength("Rolling Band Strength", Range(0, 1)) = 0.12
        _Flicker("Flicker", Range(0, 0.2)) = 0.04
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        Pass
        {
            Name "CRT"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Assets/_AlexAvgurenok/Shaders/PSX/PSXLdr.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_point_clamp);

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_TexelSize;
                half4 _PhosphorColor;
                half4 _GlassColor;
                half _GlowStrength;
                half _ScanlinesPerPixel;
                half _ScanlineDepth;
                half _Vignette;
                half _RollSpeed;
                half _RollStrength;
                half _Flicker;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half fog : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = input.uv;
                output.fog = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            half Mask(float2 uv)
            {
                return SAMPLE_TEXTURE2D(_MainTex, sampler_point_clamp, uv).r;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 uv = input.uv;
                float2 texel = _MainTex_TexelSize.xy;

                half core = Mask(uv);
                // Phosphor bleed: the eight neighbours, one text pixel away.
                half halo = 0;
                halo += Mask(uv + float2(texel.x, 0)) + Mask(uv - float2(texel.x, 0));
                halo += Mask(uv + float2(0, texel.y)) + Mask(uv - float2(0, texel.y));
                halo += 0.5 * (Mask(uv + texel) + Mask(uv - texel) + Mask(uv + float2(texel.x, -texel.y)) + Mask(uv + float2(-texel.x, texel.y)));
                halo /= 6.0;

                // Scanlines: dark gaps between beam rows, several per text pixel row.
                float row = uv.y * _MainTex_TexelSize.w * _ScanlinesPerPixel;
                half scan = 1.0 - _ScanlineDepth * pow(abs(sin(row * PI)), 2.0);

                // Slow bright band rolling down, plus a little flicker.
                float t = _Time.y;
                half band = 1.0 + _RollStrength * exp(-pow((frac(uv.y + t * _RollSpeed) - 0.5) * 6.0, 2.0));
                half flicker = 1.0 - _Flicker * (0.5 + 0.5 * sin(t * 61.0) * sin(t * 23.7));

                // Corner vignette of a curved tube.
                float2 c = uv * 2.0 - 1.0;
                half vignette = saturate(1.0 - _Vignette * dot(c * c, c * c) * 0.5);

                half3 glass = _GlassColor.rgb * (0.85 + 0.15 * scan);
                half3 lit = _PhosphorColor.rgb * (core + _GlowStrength * halo * (1.0 - core));
                half3 color = (glass + lit * scan) * band * flicker * vignette;

                // Phosphor colors go up to 2.6 (HDR era): clip by hue, or red/amber states clip to yellow-white.
                color = PSXClipToLdr(MixFog(color, input.fog));
                return half4(color, 1);
            }
            ENDHLSL
        }
    }
}
