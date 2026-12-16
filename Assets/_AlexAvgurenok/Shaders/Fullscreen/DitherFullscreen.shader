// Fullscreen ordered dither + color quantization, drawn by DitherRendererFeature via AddBlitPass
// (source arrives in _BlitTexture). Two passes with the HUD canvas drawn between them (AfterPostOrder):
//   0 "Dither"   - quantization, last: the HUD goes through it too.
//   1 "Vignette" - the pixel vignette, before the HUD, so it never covers it.
//
// Intentionally the only quantization/dither in the project: "IRON MAW/PSX Lit" does not quantize,
// it happens here once, in display space after tonemapping.
Shader "Hidden/IRON MAW/Dither Fullscreen"
{
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" }
        ZTest Always ZWrite Off Cull Off Blend Off

        HLSLINCLUDE
        // 3.5 (#pragma per pass) is the WebGL2/GLES3 ceiling: no Texture.Load or integer math beyond ES 3.0.
        // The source is read with a point sample on Blit.hlsl texcoord, which handles scale/bias and flip.
        // No keywords: all modes are uniform branches, so one variant per API in the web build.

        // Core.hlsl is needed for the XR macros, as in URP CoreBlit.shader.
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

        float _LevelsMinusOne;
        float _InvLevelsMinusOne;
        float _UseBayer8;
        float _NoiseMix;
        float _DitherAmplitude;
        float _PerceptualQuantize;
        float _ChromaLock;       // 0..1, near-gray channels flip together (no single-channel specks)
        float4 _ShadowSteps;     // x = toe end t (display value), y = step split k at black, z = (1 - k) / t, w = u at t
        float4 _PatternOffset;   // xy = integer grid offset, z = film frame index (wrapped on CPU)
        float _EnableScanlines;
        float _ScanlineIntensity;
        float _InvScanlinePeriod;
        // Pixel vignette (replaces URP Vignette): xy = center, z = start radius, w = 1 / falloff width.
        // Radius: 1 at the edge midpoints, ~1.41 at the corners.
        float4 _PixelVignetteParams;
        float4 _PixelVignetteColor;   // rgb = color in sRGB, a = x-axis scale (aspect when rounded, else 1)
        float _PixelVignetteSteps;

        // Arithmetic Bayer: cheaper than a dynamically indexed const array and GLES3-safe.
        float Bayer2(float2 a)
        {
            a = floor(a);
            return frac(a.x * 0.5 + a.y * a.y * 0.75);
        }
        #define Bayer4(a) (Bayer2(0.5 * (a)) * 0.25 + Bayer2(a))
        #define Bayer8(a) (Bayer4(0.5 * (a)) * 0.25 + Bayer4(a))

        // Breaks grid regularity: this is what makes it "grain" rather than a "filter".
        // Hash without Sine (Hoskins), hash12. Do NOT use the 443.897/441.423 multiplier variant:
        // its argument quickly exceeds 2^24/443, float32 loses all fractional bits and the hash
        // returns 0 for the whole screen. 0.1031 keeps the argument small (verified uniform in fp32).
        // Must be float, not half: mediump on mobile/web GPUs collapses the hash into bands.
        float Hash21(float2 p)
        {
            float3 p3 = frac(p.xyx * 0.1031);
            p3 += dot(p3, p3.yzx + 33.33);
            return frac((p3.x + p3.y) * p3.z);
        }

        float4 FragDither(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

            float4 col = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, input.texcoord, 0);

            // Target pixel = game pixel: the pass runs inside the game camera's ~360p RT.
            float2 pixel = floor(input.positionCS.xy);
            float2 p = pixel + _PatternOffset.xy;

            // Centered so the mean threshold is exactly 0: otherwise each pattern shift moves the
            // frame's average brightness, read as a dark/light flicker on gradients.
            float ordered = _UseBayer8 > 0.5 ? Bayer8(p) + 1.0 / 128.0 : Bayer4(p) + 1.0 / 32.0;
            // Hash input kept small (pixel wrapped to 256, frame offset < 64*~5): at ~40000 (old
            // z*37.19) fp32 frac() kept ~10 bits, the noise went correlated and its mean drifted per frame.
            float grain = Hash21(fmod(pixel, 256.0) + _PatternOffset.xy + _PatternOffset.z * float2(5.17, 3.71));
            float threshold = (lerp(ordered, grain, _NoiseMix) - 0.5) * _DitherAmplitude;

            // Quantize in display (sRGB) space: linear steps tear shadows into wide bands where the grid shows.
            float3 value = saturate(col.rgb);
        #if !defined(UNITY_COLORSPACE_GAMMA)
            if (_PerceptualQuantize > 0.5) value = LinearToSRGB(value);
        #endif
            // Shadow toe: below t the quantization step shrinks smoothly to 1/k at black (slope k -> 1 over
            // [0, t], then the stock uniform steps shifted up). Without it a faint fog veil over a dark
            // scene sits mid-way inside the first ~23/255 step and the whole screen turns into a 0/23 checker.
            // The CPU picks t so the shift (w - t) is a whole number of steps: above the toe every level and
            // white land exactly where they were without it.
            float3 u = value;
            if (_ShadowSteps.y > 1.0)
            {
                float t = _ShadowSteps.x, k = _ShadowSteps.y, c = _ShadowSteps.z;
                u = value < t ? value * (k + 0.5 * c * value) : value + (_ShadowSteps.w - t);
            }
            // Chroma lock: R, G and B share the threshold but not their phase inside a step, so on a near-gray
            // pixel one channel often flips alone - an isolated green speck (green dominates luma). Pull each
            // channel's phase toward the phase of the channel mean (wrapped delta), weighted by how close the
            // channel is to the mean (0 at >= 1 step: saturated colors untouched). Max hue error 0.25 * lock step.
            float3 s = u * _LevelsMinusOne;
            float3 rounded = floor(s + 0.5);
            float3 phase = s + 0.5 - rounded;
            float m = (s.r + s.g + s.b) * (1.0 / 3.0);
            float3 dPhase = frac(m + 0.5) - phase;
            dPhase -= round(dPhase);
            phase += dPhase * (_ChromaLock * saturate(1.0 - abs(s - m)));
            u = max(rounded + floor(phase + threshold), 0.0) * _InvLevelsMinusOne;
            if (_ShadowSteps.y > 1.0)
            {
                float t = _ShadowSteps.x, k = _ShadowSteps.y, c = _ShadowSteps.z;
                // Inverse of u = k v + c v^2 / 2 (c < 0): v = (sqrt(k^2 + 2 c u) - k) / c.
                float3 lo = (sqrt(max(k * k + 2.0 * c * u, 0.0)) - k) / c;
                value = u < _ShadowSteps.w ? lo : u - (_ShadowSteps.w - t);
            }
            else value = u;
            value = saturate(value);
        #if !defined(UNITY_COLORSPACE_GAMMA)
            if (_PerceptualQuantize > 0.5) value = SRGBToLinear(value);
        #endif
            col.rgb = value;

            if (_EnableScanlines > 0.5)
            {
                float scanlineMask = step(0.5, frac(pixel.y * _InvScanlinePeriod));
                col.rgb *= lerp(1.0, 1.0 - _ScanlineIntensity, scanlineMask);
            }

            return col;
        }

        // Vignette at game resolution: the URP falloff posterized into a few bands with Bayer between them,
        // so the edge reads as 270p pixels instead of a smooth gradient. Lerp toward the color (not URP's
        // multiply) so a white ghost vignette works too. Only enqueued while the vignette is on.
        float4 FragVignette(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

            float4 col = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, input.texcoord, 0);
            float2 pixel = floor(input.positionCS.xy);

            float2 d = (input.texcoord - _PixelVignetteParams.xy) * 2.0;
            d.x *= _PixelVignetteColor.a;
            float amount = saturate((length(d) - _PixelVignetteParams.z) * _PixelVignetteParams.w);
            // Screen-locked Bayer (no pattern offset): the band edges must not crawl.
            amount = saturate(floor(amount * _PixelVignetteSteps + Bayer4(pixel) + 1.0 / 32.0) / _PixelVignetteSteps);
            // Blend in sRGB: in linear a 30% white already reads as ~60% on screen.
            float3 srgb = LinearToSRGB(saturate(col.rgb));
            col.rgb = SRGBToLinear(lerp(srgb, _PixelVignetteColor.rgb, amount));
            return col;
        }
        ENDHLSL

        Pass
        {
            Name "Dither"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment FragDither
            ENDHLSL
        }

        Pass
        {
            Name "Vignette"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment FragVignette
            ENDHLSL
        }
    }
    Fallback Off
}
