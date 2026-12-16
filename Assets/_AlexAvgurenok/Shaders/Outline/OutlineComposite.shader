// Outlines around OutlineMask silhouettes: a fullscreen triangle alpha-blended straight into the
// camera color, no frame copy. One pass for both systems: R = distant marks, G = aimed item.
//
// Cost: per pixel of thickness, a ring of 4 or 8 point samples of RG8 (both masks in one sample)
// plus the center; thickness 1/2 -> 9/17 samples with diagonals. Only inside the scissor rect the
// feature computes from silhouette screen bounds. Empty pixels are clipped before blending.
Shader "Hidden/IRON MAW/Outline Composite"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }

        // WebGL2 ceiling: no Texture.Load or integer math, point sample at texel-center UV. No keywords.
        HLSLINCLUDE
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_IronMawOutlineMask);
            float4 _IronMawOutlineParams;   // xy = 1/mask size, z = 1 for diagonals, w = max thickness
            float4 _IronMawOutlineThickness; // x = mark, y = aim, z = anomaly thickness, in pixels; w = 1: anomaly occluder test
            // Camera depth copy, bound only by the before-fog anomaly pass (w = 1).
            TEXTURE2D_FLOAT(_IronMawSceneDepth);
            half4 _IronMawMarkColor;         // rgb = mark color, a = overall strength
            half4 _IronMawAimColor;          // rgb = aim color (already blended with "blocked"), a = opacity
            half4 _IronMawAnomalyColors[8];  // per curse type (mask A = slot)

            // Own triangle from SV_VertexID: Blit.hlsl Vert() needs _BlitScaleBias, which a bare DrawProcedural never sets.
            float4 Vert(uint vertexID : SV_VertexID) : SV_POSITION
            {
                return GetFullScreenTriangleVertexPosition(vertexID);
            }

            // Mask and target are same-size render textures, so pixels map 1:1 and no flip is needed.
            half2 Mask(float2 pixel)
            {
                return SAMPLE_TEXTURE2D_LOD(_IronMawOutlineMask, sampler_PointClamp, pixel * _IronMawOutlineParams.xy, 0).rg;
            }

            half4 MaskAll(float2 pixel)
            {
                return SAMPLE_TEXTURE2D_LOD(_IronMawOutlineMask, sampler_PointClamp, pixel * _IronMawOutlineParams.xy, 0);
            }

            float SceneEyeDepth(float2 pixel)
            {
                float raw = SAMPLE_TEXTURE2D_LOD(_IronMawSceneDepth, sampler_PointClamp, pixel * _IronMawOutlineParams.xy, 0).r;
                return LinearEyeDepth(raw, _ZBufferParams);
            }

            // Keeps the strongest anomaly sample, its color slot and the item pixel it came from.
            void TakeAnomaly(float2 at, inout half best, inout half slot, inout float2 from)
            {
                half4 s = MaskAll(at);
                if (s.b > best) { best = s.b; slot = s.a; from = at; }
            }

            // Anomaly ring around a whole-pixel wobble of p, so the contour floats around the item instead of hugging it.
            // xy = alpha, slot; zw = the item pixel the ring belongs to.
            float4 AnomalyRing(float2 p, float t)
            {
                float2 wobble = round(float2(sin(p.y * 0.21 + t * 2.3), sin(p.x * 0.17 + t * 1.7)));
                float2 q = p + wobble;
                half best = 0, slot = 0;
                float2 from = p;
                UNITY_LOOP
                for (float k = 1.0; k <= _IronMawOutlineThickness.z; k += 1.0)
                {
                    TakeAnomaly(q + float2(k, 0), best, slot, from);
                    TakeAnomaly(q - float2(k, 0), best, slot, from);
                    TakeAnomaly(q + float2(0, k), best, slot, from);
                    TakeAnomaly(q - float2(0, k), best, slot, from);
                    TakeAnomaly(q + float2(k, k), best, slot, from);
                    TakeAnomaly(q - float2(k, k), best, slot, from);
                    TakeAnomaly(q + float2(k, -k), best, slot, from);
                    TakeAnomaly(q + float2(-k, k), best, slot, from);
                }
                return float4(best, slot, from);
            }

            half4 Frag(float4 positionCS : SV_POSITION) : SV_Target
            {
                float2 p = positionCS.xy;   // pixel center (x + 0.5)

                // Anomalies first: own channel, own (floating) ring; skipped entirely when none is drawn.
                half anomalyAlpha = 0;
                half3 anomalyRgb = 0;
                UNITY_BRANCH
                if (_IronMawOutlineThickness.z > 0.5)
                {
                    half4 here = MaskAll(p);
                    float4 ring = AnomalyRing(p, _Time.y);
                    // Outside the silhouette only, and never over the aimed item.
                    anomalyAlpha = saturate(ring.x - here.b) * (1.0 - here.g);
                    int slot = (int)clamp(floor(ring.y * 8.0), 0.0, 7.0);
                    anomalyRgb = _IronMawAnomalyColors[slot].rgb;

                    // Before-fog pass: fog is applied by the depth under THIS pixel. Where that is a much nearer
                    // occluder (a bush in front of the item), the ring would get the bush's thin fog and glow
                    // across the map, so it is dropped there. Soft 0.6..0.8 band: ground just below a lying
                    // item at grazing angles is slightly nearer too and must keep its ring.
                    UNITY_BRANCH
                    if (_IronMawOutlineThickness.w > 0.5 && anomalyAlpha > 0.004)
                    {
                        float itemEye = SceneEyeDepth(ring.zw);
                        float hereEye = SceneEyeDepth(p);
                        anomalyAlpha *= saturate((hereEye / max(itemEye, 1e-3) - 0.6) * 5.0);
                    }
                }

                half2 center = Mask(p);
                half2 ring = 0;

                // Rings at EVERY distance 1..t, otherwise silhouettes thinner than t fall between samples.
                UNITY_LOOP
                for (float k = 1.0; k <= _IronMawOutlineParams.w; k += 1.0)
                {
                    half2 r = max(max(Mask(p + float2(k, 0)), Mask(p - float2(k, 0))),
                                  max(Mask(p + float2(0, k)), Mask(p - float2(0, k))));

                    // Without diagonals the outline is 4-connected and corners read as rounded.
                    UNITY_BRANCH
                    if (_IronMawOutlineParams.z > 0.5)
                    {
                        r = max(r, max(max(Mask(p + float2(k, k)), Mask(p - float2(k, k))),
                                       max(Mask(p + float2(k, -k)), Mask(p + float2(-k, k)))));
                    }

                    ring.x = k <= _IronMawOutlineThickness.x ? max(ring.x, r.x) : ring.x;
                    ring.y = k <= _IronMawOutlineThickness.y ? max(ring.y, r.y) : ring.y;
                }

                // Only OUTSIDE the silhouette (inside, neighbors are not brighter than center), so the item
                // keeps its scene lighting. Distant marks are not drawn over the aimed item's silhouette.
                half markAlpha = saturate(ring.x - center.x) * (1.0 - center.y) * _IronMawMarkColor.a;
                half aimAlpha = saturate(ring.y - center.y) * _IronMawAimColor.a;

                half alpha = max(max(markAlpha, aimAlpha), anomalyAlpha);
                clip(alpha - 0.004);

                // Aim wins where outlines overlap, then the anomaly, then the distant mark.
                half3 rgb = aimAlpha >= max(markAlpha, anomalyAlpha) ? _IronMawAimColor.rgb
                          : anomalyAlpha >= markAlpha ? anomalyRgb : _IronMawMarkColor.rgb;
                return half4(rgb, alpha);
            }

            // Passes 1-2 (before-fog anomaly pass only, _IronMawSceneDepth = camera depth attachment): the item's raw
            // depth under ring pixels whose background is FARTHER (sky, distant ground), written into the depth copy
            // so VF2 fogs the ring like the item. Nearer backgrounds are left alone (the composite fades those rings).
            float RingItemDepth(float2 p)
            {
                clip(_IronMawOutlineThickness.z - 0.5);
                half4 here = MaskAll(p);
                float4 ring = AnomalyRing(p, _Time.y);
                clip(ring.x - here.b - 0.004);
                float itemRaw = SAMPLE_TEXTURE2D_LOD(_IronMawSceneDepth, sampler_PointClamp, ring.zw * _IronMawOutlineParams.xy, 0).r;
                clip(SceneEyeDepth(p) - LinearEyeDepth(itemRaw, _ZBufferParams) - 0.01);
                return itemRaw;
            }

            float4 FragRingDepthColor(float4 positionCS : SV_POSITION) : SV_Target
            {
                return float4(RingItemDepth(positionCS.xy), 0, 0, 0);
            }

            void FragRingDepthZ(float4 positionCS : SV_POSITION, out float depth : SV_Depth)
            {
                depth = RingItemDepth(positionCS.xy);
            }
        ENDHLSL

        Pass
        {
            Name "OutlineComposite"
            ZTest Always ZWrite Off Cull Off
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5
            ENDHLSL
        }

        Pass
        {
            Name "AnomalyRingDepthColor" // R32_SFloat depth copy
            ZTest Always ZWrite Off Cull Off
            Blend Off
            ColorMask R

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragRingDepthColor
            #pragma target 3.5
            ENDHLSL
        }

        Pass
        {
            Name "AnomalyRingDepthZ" // depth-format copy (depth prepass)
            ZTest Always ZWrite On Cull Off
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragRingDepthZ
            #pragma target 3.5
            ENDHLSL
        }
    }
    Fallback Off
}
