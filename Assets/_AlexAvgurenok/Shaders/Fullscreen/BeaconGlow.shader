// Fullscreen, mesh-free beacon signal (see BeaconGlowFeature). PoiBeacon projects its own screen
// position in C#, so no vertex pipeline: the far clip plane and small-object culling can't drop it.
// Additive (Blend One One) on HDR camera color, before post so Bloom picks it up.
Shader "Hidden/IRON MAW/Beacon Glow"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "BeaconGlow"

            ZWrite Off
            ZTest Always
            Cull Off
            Blend One One

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            TEXTURE2D(_GlowMap);
            SAMPLER(sampler_GlowMap);
            float4 _BeaconScreenPos; // xy = viewport position, z = aspect, w = radius (screen-height fraction)
            float4 _BeaconColor;     // linear HDR, already scaled by PoiBeacon

            half4 Frag(Varyings input) : SV_Target
            {
                float2 dir = input.texcoord - _BeaconScreenPos.xy;
                dir.x *= max(_BeaconScreenPos.z, 0.1);
                float radius = max(_BeaconScreenPos.w, 0.0001);
                float dist = length(dir);
                if (dist > radius)
                    return 0;

                // Full 2D sample: radial sprites look the same, star sprites (Carrier beacon flare rays) keep their rays.
                // Shape lives in alpha (premultiplied additive).
                float4 tex = SAMPLE_TEXTURE2D_LOD(_GlowMap, sampler_GlowMap, 0.5 + 0.5 * dir / radius, 0);
                return half4(_BeaconColor.rgb * tex.rgb * tex.a, 0);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
