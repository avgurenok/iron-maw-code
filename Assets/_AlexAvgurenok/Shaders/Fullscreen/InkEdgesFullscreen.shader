// Cartoon ink edges for the whole world, drawn by InkEdgesRendererFeature before the transparents and the
// volumetric fog (fog veils distant lines). Reads the camera depth (_BlitTexture) and a copy of the opaque
// frame (_InkScene); edge pixels are rewritten (alpha 1), all others return alpha 0 and stay untouched.
//
// Detection: Laplacian of inverse eye depth (w = 1/z). For any plane w is affine in screen space, so the
// Laplacian is exactly 0 on flat faces at any viewing angle (no grazing-angle false lines on the ground).
//   L < 0 strongly  -> near side of a silhouette or a convex crease: the line lands on the front object, 1 px.
//   L > 0 moderately -> concave crease (wall meets floor); suppressed when huge (far side of a silhouette).
// Breakup: world-space value noise thins and gaps the lines, distance fade hands far ones to the fog.
Shader "Hidden/IRON MAW/Ink Edges Fullscreen"
{
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" }
        ZTest Always ZWrite Off Cull Off
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            Name "InkEdges"

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            float4 _InkTexel;        // xy = 1 / depth size, zw = depth size
            float4 _InkColor;        // rgb = ink color (sRGB), a = max opacity (perceptual)
            float4 _InkConvex;       // x = start, y = full (relative -L), z = crease weight
            float4 _InkConcave;      // x = start, y = full (relative +L), z = weight, w = silhouette cut (+L above it = far side)
            float4 _InkFade;         // x = fade start m, y = 1 / (fade end - start), z = debug mode, w = 2.2 in linear color space else 1
            float4 _InkBreakup;      // x = 1 / cell size m, y = amount 0..1, z = gap softness, w = inner second silhouette pixel weight (2 px)

            float4 _InkAngle;        // x = bend (1 - cos) where geometric crease lines start, y = full
            float4 _InkGlow;        // rgb = rim tint for dim surfaces (sRGB, normalized), a = lift per unit of neighbor luma
            float4 _InkGlowParams;   // x = max lift (sRGB), y..z = surface luma range (sRGB) where the line turns from rim to dark ink

            // Copy of the opaque frame (linear), same size as the depth: the line color depends on the surface.
            TEXTURE2D_X(_InkScene);

            float4 _InkFoliageParams; // x = contour weight on foliage (vs non-foliage), y = far-side ring weight around foliage

            // Global, set per pass by InkEdgesRendererFeature: 1 = the second pass after FogPierce, which inks ONLY pixels a
            // pierce material marked with opaque alpha ~0.875 (_InkFoliage 0.25, e.g. the SignalYellow coat); the
            // pierce draw comes after the first ink pass and would paint over its lines.
            float _InkPierceOnly;

            float IsPierceMarked(float2 uv)
            {
                float a = SAMPLE_TEXTURE2D_X_LOD(_InkScene, sampler_PointClamp, uv, 0).a;
                return (a > 0.8 && a < 0.95) ? 1.0 : 0.0;
            }

            // PSX Lit writes opaque alpha 0.5 for _InkFoliage materials, 1 for solid ones; a cleared 0 is not foliage.
            float IsFoliage(float2 uv)
            {
                float a = SAMPLE_TEXTURE2D_X_LOD(_InkScene, sampler_PointClamp, uv, 0).a;
                return (a > 0.25 && a < 0.75) ? 1.0 : 0.0;
            }

            // Opaque alpha ~0.125 = "no ink" (depth-writing particles, e.g. PSXSnowfall flakes): never outlined.
            float IsNoInk(float2 uv)
            {
                float a = SAMPLE_TEXTURE2D_X_LOD(_InkScene, sampler_PointClamp, uv, 0).a;
                return (a > 0.05 && a < 0.2) ? 1.0 : 0.0;
            }

            float3 SceneColor(float2 uv)
            {
                return SAMPLE_TEXTURE2D_X_LOD(_InkScene, sampler_PointClamp, uv, 0).rgb;
            }

            float Luma(float3 c)
            {
                return dot(c, float3(0.299, 0.587, 0.114));
            }

            float RawDepth(float2 uv)
            {
                return SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, uv, 0).r;
            }

            bool IsSky(float raw)
            {
            #if UNITY_REVERSED_Z
                return raw <= 0.000001;
            #else
                return raw >= 0.999999;
            #endif
            }

            float InvEye(float raw)
            {
                // Sky keeps a tiny w so silhouettes against it still read as a huge jump.
                return IsSky(raw) ? 1e-5 : 1.0 / LinearEyeDepth(raw, _ZBufferParams);
            }

            float Hash3(float3 p)
            {
                p = frac(p * 0.3183099 + 0.1);
                p *= 17.0;
                return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
            }

            float ValueNoise(float3 x)
            {
                float3 i = floor(x);
                float3 f = frac(x);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(lerp(Hash3(i + float3(0, 0, 0)), Hash3(i + float3(1, 0, 0)), f.x),
                                 lerp(Hash3(i + float3(0, 1, 0)), Hash3(i + float3(1, 1, 0)), f.x), f.y),
                            lerp(lerp(Hash3(i + float3(0, 0, 1)), Hash3(i + float3(1, 0, 1)), f.x),
                                 lerp(Hash3(i + float3(0, 1, 1)), Hash3(i + float3(1, 1, 1)), f.x), f.y), f.z);
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;
                float2 t = _InkTexel.xy;
                if (_InkPierceOnly > 0.5 && IsPierceMarked(uv) < 0.5) return half4(0, 0, 0, 0);

                float raw0 = RawDepth(uv);
                float debugMode = round(_InkFade.z);
                // Debug 3: 1 m depth stripes (sky red) to see what the depth texture holds.
                if (debugMode == 3.0) return IsSky(raw0) ? half4(1, 0, 0, 1) : half4(frac(LinearEyeDepth(raw0, _ZBufferParams)).xxx, 1);
                if (IsSky(raw0)) return half4(0, 0, 0, 0);

                float rawL = RawDepth(uv - float2(t.x, 0));
                float rawR = RawDepth(uv + float2(t.x, 0));
                float rawD = RawDepth(uv - float2(0, t.y));
                float rawU = RawDepth(uv + float2(0, t.y));
                float w0 = InvEye(raw0);
                float wL = InvEye(rawL);
                float wR = InvEye(rawR);
                float wD = InvEye(rawD);
                float wU = InvEye(rawU);

                // Per axis, so a crease along one axis is not diluted by the flat other axis.
                float lx = (wL + wR - 2.0 * w0) / w0;
                float ly = (wD + wU - 2.0 * w0) / w0;
                // Frame border: the clamped sampler returns the pixel itself for the missing neighbor, which turns
                // any depth slope into a fake crease (a 1 px line along the screen edge). Drop that axis there.
                float axisX = (uv.x - t.x > 0.0 && uv.x + t.x < 1.0) ? 1.0 : 0.0;
                float axisY = (uv.y - t.y > 0.0 && uv.y + t.y < 1.0) ? 1.0 : 0.0;
                lx *= axisX;
                ly *= axisY;
                float convexL = max(-lx, -ly);
                float concaveL = max(lx, ly);

                float convex = smoothstep(_InkConvex.x, _InkConvex.y, convexL);
                // Silhouettes (big jumps) full strength, mild convex creases weighted.
                float silhouette = smoothstep(_InkConcave.w * 0.5, _InkConcave.w, convexL);
                convex *= lerp(_InkConvex.z, 1.0, silhouette);

                float farSide = smoothstep(_InkConcave.w * 0.5, _InkConcave.w, concaveL);
                float concave = smoothstep(_InkConcave.x, _InkConcave.y, concaveL) * (1.0 - farSide) * _InkConcave.z;

                // Geometric crease: the REAL angle between the faces meeting at this pixel, from world positions.
                // The Laplacian above measures the bend in screen space, so a 90 deg corner with one face frontal and
                // the other at 45 deg reads ~0.004 (under threshold): door jambs lost their line. bend = 1 - cos.
                // Gated off near silhouettes (there the neighbor is another object). Sign of the Laplacian = convex/concave.
                // View space, not world: far down the route (|z| ~ 20 km) world floats have ~2 mm steps, while
                // neighbor pixels on close surfaces (own body, floor) are 1-3 mm apart, so world-space angles were
                // noise = ink speckles all over near objects. Angles do not depend on the frame.
                {
                    float3 p0 = ComputeViewSpacePosition(uv, raw0, UNITY_MATRIX_I_P);
                    float3 pL = ComputeViewSpacePosition(uv - float2(t.x, 0), rawL, UNITY_MATRIX_I_P);
                    float3 pR = ComputeViewSpacePosition(uv + float2(t.x, 0), rawR, UNITY_MATRIX_I_P);
                    float3 pD = ComputeViewSpacePosition(uv - float2(0, t.y), rawD, UNITY_MATRIX_I_P);
                    float3 pU = ComputeViewSpacePosition(uv + float2(0, t.y), rawU, UNITY_MATRIX_I_P);
                    float bendX = 1.0 - dot(SafeNormalize(p0 - pL), SafeNormalize(pR - p0));
                    float bendY = 1.0 - dot(SafeNormalize(p0 - pD), SafeNormalize(pU - p0));
                    float gateX = 1.0 - smoothstep(_InkConcave.w * 0.25, _InkConcave.w * 0.5, abs(lx));
                    float gateY = 1.0 - smoothstep(_InkConcave.w * 0.25, _InkConcave.w * 0.5, abs(ly));
                    float angX = smoothstep(_InkAngle.x, _InkAngle.y, bendX) * gateX * axisX;
                    float angY = smoothstep(_InkAngle.x, _InkAngle.y, bendY) * gateY * axisY;
                    float angConvex = max(lx < 0.0 ? angX : 0.0, ly < 0.0 ? angY : 0.0);
                    float angConcave = max(lx > 0.0 ? angX : 0.0, ly > 0.0 ? angY : 0.0);
                    convex = max(convex, angConvex * _InkConvex.z);
                    concave = max(concave, angConcave * _InkConcave.z);
                }

                // 2 px silhouettes, grown INWARD (_InkBreakup.w = weight): a pixel whose neighbor is the near side of a
                // silhouette and that sits on the same surface as that neighbor gets ink too. Never the background
                // pixel: VF2 fog runs after this pass and veils it with the background's (thicker) fog, which turned
                // the outer pixel into a grey translucent smear. Inner creases stay 1 px (comic line weight).
                if (_InkBreakup.w > 0.0)
                {
                    float wL2 = InvEye(RawDepth(uv - float2(2.0 * t.x, 0)));
                    float wR2 = InvEye(RawDepth(uv + float2(2.0 * t.x, 0)));
                    float wD2 = InvEye(RawDepth(uv - float2(0, 2.0 * t.y)));
                    float wU2 = InvEye(RawDepth(uv + float2(0, 2.0 * t.y)));
                    // Neighbor Laplacians; their frame-border axes are dropped like ours (2 px margin).
                    float ax2 = (uv.x - 2.0 * t.x > 0.0 && uv.x + 2.0 * t.x < 1.0) ? 1.0 : 0.0;
                    float ay2 = (uv.y - 2.0 * t.y > 0.0 && uv.y + 2.0 * t.y < 1.0) ? 1.0 : 0.0;
                    float nX = max(-(wL2 + w0 - 2.0 * wL) / wL, -(w0 + wR2 - 2.0 * wR) / wR) * ax2;
                    float nY = max(-(wD2 + w0 - 2.0 * wD) / wD, -(w0 + wU2 - 2.0 * wU) / wU) * ay2;
                    // Same surface: our own Laplacian on that axis is small (a far-side pixel has a huge +L).
                    float sameX = 1.0 - smoothstep(_InkConcave.w * 0.25, _InkConcave.w * 0.5, abs(lx));
                    float sameY = 1.0 - smoothstep(_InkConcave.w * 0.25, _InkConcave.w * 0.5, abs(ly));
                    float inner = max(smoothstep(_InkConcave.w * 0.5, _InkConcave.w, nX) * sameX,
                                      smoothstep(_InkConcave.w * 0.5, _InkConcave.w, nY) * sameY);
                    convex = max(convex, inner * _InkBreakup.w);
                }

                // Fade and breakup follow the nearest sample: on a far-side pixel that is the front object, so both
                // pixels of a 2 px silhouette share one distance fade and one noise cell.
                float2 uvL = uv - float2(t.x, 0);
                float2 uvR = uv + float2(t.x, 0);
                float2 uvD = uv - float2(0, t.y);
                float2 uvU = uv + float2(0, t.y);
                float wNear = w0;
                float rawNear = raw0;
                float2 uvNear = uv;
                if (wL > wNear) { wNear = wL; rawNear = rawL; uvNear = uvL; }
                if (wR > wNear) { wNear = wR; rawNear = rawR; uvNear = uvR; }
                if (wD > wNear) { wNear = wD; rawNear = rawD; uvNear = uvD; }
                if (wU > wNear) { wNear = wU; rawNear = rawU; uvNear = uvU; }

                // Foliage (PSX Lit _InkFoliage, carried in the opaque alpha): leaf-on-leaf edges are dropped, only the
                // contour against something that is not foliage stays (weight x), and the far-side ring of a
                // foliage silhouette (2 px outer line on the background) gets weight y. Solid objects are untouched.
                float fC = IsFoliage(uv);
                float anySolid = 1.0 - min(min(IsFoliage(uvL), IsFoliage(uvR)), min(IsFoliage(uvD), IsFoliage(uvU)));
                float foliageWeight = lerp(1.0, anySolid * _InkFoliageParams.x, fC);
                foliageWeight = lerp(foliageWeight, _InkFoliageParams.y, (1.0 - fC) * IsFoliage(uvNear));
                // No-ink particles: neither the particle pixel nor the background ring around it gets a line.
                foliageWeight *= 1.0 - max(IsNoInk(uv), IsNoInk(uvNear));
                convex *= foliageWeight;
                concave *= foliageWeight;

                // Debug 4: threshold map of max(|lx|,|ly|): >0.002 loses red, >0.006 green, >0.05 blue (black = silhouette).
                if (debugMode == 4.0)
                {
                    float lap = max(abs(lx), abs(ly));
                    return half4(1.0 - step(0.002, lap), 1.0 - step(0.006, lap), 1.0 - step(0.05, lap), 1);
                }

                float ink = max(convex, concave);
                if (ink <= 0.001) return half4(0, 0, 0, 0);

                float eye = 1.0 / wNear;
                ink *= 1.0 - saturate((eye - _InkFade.x) * _InkFade.y);

                // World-anchored breakup: lines thin out and open gaps instead of a solid wire grid.
                float3 world = ComputeWorldSpacePosition(uv, rawNear, UNITY_MATRIX_I_VP);
                float n = ValueNoise(world * _InkBreakup.x);
                float keep = smoothstep(_InkBreakup.y - _InkBreakup.z, _InkBreakup.y + _InkBreakup.z, n);
                ink *= lerp(1.0, keep, saturate(_InkBreakup.y * 2.0));

                // Debug 1 = lines in red, 2 = lines in black (after fade and breakup, ignore color and opacity).
                // Red exaggerates weak lines (quantization turns a faint pink into red): judge strength in mode 2.
                if (debugMode == 2.0) return half4(0, 0, 0, saturate(ink));
                if (debugMode == 1.0) return half4(1, 0, 0, saturate(ink));

                // Adaptive navy ink, all math in perceptual (sRGB) space, written back opaque.
                //   Lit surface      -> the line is dark navy (lerp toward _InkColor by opacity * ink).
                //   Dim surface      -> the line is a faint cold rim slightly LIGHTER than the surface; the lift
                //                       scales with the brightest of the 5 samples (the other side of the edge),
                //                       so in pitch black both sides are ~0 and the darkness stays untouched.
                float invGamma = 1.0 / _InkFade.w;
                float3 scene = pow(max(SceneColor(uv), 0.0), invGamma);
                float lumaMax = max(max(Luma(SceneColor(uv - float2(t.x, 0))), Luma(SceneColor(uv + float2(t.x, 0)))),
                                    max(Luma(SceneColor(uv - float2(0, t.y))), Luma(SceneColor(uv + float2(0, t.y)))));
                lumaMax = pow(max(max(lumaMax, Luma(SceneColor(uv))), 0.0), invGamma);
                float luma = dot(scene, float3(0.299, 0.587, 0.114));
                float strength = saturate(ink) * saturate(_InkColor.a);

                float3 darkLine = lerp(scene, _InkColor.rgb, strength);
                float lift = min(lumaMax * _InkGlow.a, _InkGlowParams.x) * saturate(ink);
                float3 glowLine = scene + _InkGlow.rgb * lift;
                float lit = smoothstep(_InkGlowParams.y, _InkGlowParams.z, luma);
                float3 inkLine = lerp(glowLine, darkLine, lit);
                return half4(pow(max(inkLine, 0.0), _InkFade.w), 1);
            }
            ENDHLSL
        }
    }
}
