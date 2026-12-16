// IRON MAW - Black Hole (mesh material)
//
// The mesh renders as a pure black silhouette of its own shape, with gravitational lensing of
// the background around it. Replaces the donor's HDRP full-screen BlackHoleDistortion, which drew
// a screen-space circle and distorted the whole frame, including things in front of the hole.
//
// Passes:
//  "Core"       LightMode "FogPierce" (NOT UniversalForward). Black fill with ZTest/ZWrite, so walls in
//               front occlude it. VF2 fog composites AFTER the transparents, so URP's regular passes
//               would be fogged; FogPierceRendererFeature (Web_Renderer, 502) draws this pass after the
//               fog AND after the lens pass (501; the lens must never see the core in its frame copy) instead, so the silhouette reads through haze. Without the feature nothing draws it.
//  "Distortion" LightMode "BlackHoleDistortion". URP does NOT draw this pass; BlackHoleDistortionFeature
//               (Web_Renderer) draws it right after fog, reading a frame copy. Without the feature
//               the material still works as a black silhouette.
//  ShadowCaster Regular shadow (disable on the renderer if not needed).
//
// Halo: the Distortion pass draws the same mesh scaled in screen space around the projected bounds
// center by _FootprintScale (affine scale: a convex mesh with Cull Back covers each pixel once).
// That is only the footprint; the distortion field itself is radial from the center, like a real
// lens, and fades out toward _LensRadius.
//
// What may be distorted: only things behind or nearly touching the hole. Opaque scene depth is
// compared to center depth minus _ForegroundTolerance radii; anything closer is neither distorted
// nor smeared into the lens by neighboring samples (samples are depth-checked the same way).
// Explicit exclusions: materials listed in "Excluded Materials" (this shader's inspector) tag their
// pixels with stencil, which the feature turns into _BlackHoleExcludeMask; the lens treats them like
// foreground objects (keeps the monster body around the head intact).
//
// Range: vertices past the far clip are clamped to the far plane so the part of the pyramid beyond
// 115 m is not cut off. A renderer entirely beyond far clip is still CPU-culled; known limitation.

Shader "IRON MAW/Black Hole"
{
    Properties
    {
        // All sizes are in radii of the bounds' bounding sphere, so the material is mesh-scale independent.
        [Header(Lensing)]
        // Where the lens ends (distortion fades out toward this radius).
        _LensRadius             ("Lens Radius (x object radius)", Range(1.0, 4.0)) = 2.0
        // Einstein radius: at r = E the sample is pulled halfway to the center (2x magnification);
        // magnification keeps growing toward the center with no cap.
        _EinsteinRadius         ("Einstein Radius (x object radius)", Range(0.0, 1.5)) = 0.8
        _LensStrength           ("Lens Strength", Range(0.0, 1.0)) = 1.0
        // Curve sharpness n: pull = E^n / (r^n + E^n). 2 = soft lens, 4 = strong magnification at
        // the silhouette with fast falloff. Magnification 1 + (E/r)^n grows to the center for any n.
        _LensSharpness          ("Lens Sharpness", Range(1.0, 6.0)) = 4.0

        [Header(Occlusion)]
        // Scene depth closer than (center depth - N radii) = object BETWEEN hole and camera, not distorted.
        // 1.25 ~ front face + quarter radius: the monster body under the head still distorts, a pole in front does not.
        _ForegroundTolerance    ("Foreground Tolerance (x object radius)", Range(0.0, 3.0)) = 1.25
        // Depth band over which an object blends from distorted to untouched.
        _ForegroundSoftness     ("Foreground Softness (x object radius)", Range(0.01, 2.0)) = 0.35

        [Header(Advanced)]
        // Screen-space scale of the halo footprint mesh. Must cover the lens circle; raise for thin/spiky
        // meshes. Check with Debug Footprint.
        _FootprintScale         ("Footprint Scale", Range(1.0, 16.0)) = 8.0
        [Toggle] _DebugFootprint ("Debug: Tint Footprint", Float) = 0
    }

    HLSLINCLUDE
    #pragma target 3.5

    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

    CBUFFER_START(UnityPerMaterial)
        float _LensRadius;
        float _EinsteinRadius;
        float _LensStrength;
        float _LensSharpness;
        float _ForegroundTolerance;
        float _ForegroundSoftness;
        float _FootprintScale;
        float _DebugFootprint;
    CBUFFER_END

    // World center and bounding-sphere radius from the renderer AABB. For a SkinnedMeshRenderer the
    // bounds follow its rootBone, which is why the pyramid's rootBone is the Void bone it hangs on.
    float3 BlackHoleCenterWS()
    {
        return (unity_RendererBounds_Min.xyz + unity_RendererBounds_Max.xyz) * 0.5;
    }

    float BlackHoleRadiusWS()
    {
        return max(length(unity_RendererBounds_Max.xyz - unity_RendererBounds_Min.xyz) * 0.5, 1e-3);
    }

    // Clamp vertices past far clip to just inside the far plane: the XY silhouette is unchanged, and
    // empty sky / end of render (depth = far) still passes the test.
    float4 ClampToFarPlane(float4 positionCS)
    {
    #if UNITY_REVERSED_Z
        positionCS.z = max(positionCS.z, positionCS.w * 1e-5);
    #else
        positionCS.z = min(positionCS.z, positionCS.w * (1.0 - 1e-5));
    #endif
        return positionCS;
    }
    ENDHLSL

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Opaque"
            // After VF2 fog volumes (3100) and volumetric light (3101), see header.
            "Queue" = "Transparent+150"
            "IgnoreProjector" = "True"
        }

        // Core: pure black silhouette
        Pass
        {
            Name "Core"
            Tags { "LightMode" = "FogPierce" }

            ZWrite On
            ZTest LEqual
            Cull Back
            Blend Off

            HLSLPROGRAM
            #pragma vertex CoreVert
            #pragma fragment CoreFrag
            #pragma multi_compile_instancing

            struct CoreAttributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct CoreVaryings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CoreVaryings CoreVert(CoreAttributes input)
            {
                CoreVaryings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = ClampToFarPlane(TransformObjectToHClip(input.positionOS.xyz));
                return output;
            }

            // Exactly (0,0,0): no light, fog or emission, so post-processing has nothing to gray out.
            half4 CoreFrag(CoreVaryings input) : SV_Target
            {
                return half4(0.0, 0.0, 0.0, 1.0);
            }
            ENDHLSL
        }

        // Distortion: lens around the silhouette (drawn by BlackHoleDistortionFeature)
        Pass
        {
            Name "Distortion"
            Tags { "LightMode" = "BlackHoleDistortion" }

            // Depth is tested manually (with a near-contact tolerance); a hardware test would also
            // cut the monster around the head. Blend Off is safe: color depends only on the screen
            // position, so overlapping coverage writes the same value.
            ZWrite Off
            ZTest Always
            Cull Back
            Blend Off

            HLSLPROGRAM
            #pragma vertex DistortionVert
            #pragma fragment DistortionFrag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            // Post-fog frame color copy and exclusion mask, both set by BlackHoleDistortionFeature.
            TEXTURE2D(_BlackHoleGrabTexture);
            TEXTURE2D(_BlackHoleExcludeMask);

            struct DistortionAttributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct DistortionVaryings
            {
                float4 positionCS   : SV_POSITION;
                float4 screenPos    : TEXCOORD0;
                float4 centerScreen : TEXCOORD1;
                // x = object radius in pixels, y = center depth (view), z = radius in meters
                float3 lensParams   : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            DistortionVaryings DistortionVert(DistortionAttributes input)
            {
                DistortionVaryings output = (DistortionVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                float4 centerCS = TransformWorldToHClip(BlackHoleCenterWS());
                float4 positionCS = TransformObjectToHClip(input.positionOS.xyz);

                // Center behind the camera: no lens. A degenerate position means the triangle is not rasterized.
                if (centerCS.w <= _ProjectionParams.y)
                {
                    output.positionCS = float4(0.0, 0.0, -1.0, 1.0);
                    return output;
                }

                // Scale the mesh around the projected center (in NDC, z/w untouched).
                if (positionCS.w > 0.0)
                {
                    float2 centerNDC = centerCS.xy / centerCS.w;
                    float2 vertexNDC = positionCS.xy / positionCS.w;
                    positionCS.xy = (centerNDC + (vertexNDC - centerNDC) * _FootprintScale) * positionCS.w;
                }
                positionCS = ClampToFarPlane(positionCS);

                float radiusWS = BlackHoleRadiusWS();
                // abs: when rendering to an RT on D3D-like APIs the projection is Y-flipped (P[1][1] < 0).
                float radiusPixels = radiusWS * abs(UNITY_MATRIX_P[1][1]) / centerCS.w * 0.5 * _ScaledScreenParams.y;

                output.positionCS = positionCS;
                output.screenPos = ComputeScreenPos(positionCS);
                output.centerScreen = ComputeScreenPos(centerCS);
                output.lensParams = float3(radiusPixels, centerCS.w, radiusWS);
                return output;
            }

            // Scene depth behind the pixel; nothing drawn (sky, far clip) = infinitely far.
            float SceneEyeDepth(float2 uv)
            {
                float rawDepth = SampleSceneDepth(uv);
            #if UNITY_REVERSED_Z
                bool nothingRendered = rawDepth <= 1e-6;
            #else
                bool nothingRendered = rawDepth >= 1.0 - 1e-6;
            #endif
                return nothingRendered ? 1e9 : LinearEyeDepth(rawDepth, _ZBufferParams);
            }

            bool IsExcluded(float2 uv)
            {
                return SAMPLE_TEXTURE2D_LOD(_BlackHoleExcludeMask, sampler_PointClamp, uv, 0).r > 0.5;
            }

            half4 DistortionFrag(DistortionVaryings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float2 uv = input.screenPos.xy / input.screenPos.w;
                float2 centerUV = input.centerScreen.xy / input.centerScreen.w;
                float radiusPixels = max(input.lensParams.x, 1e-3);
                float centerDepth = input.lensParams.y;
                float radiusWS = input.lensParams.z;

                // r = distance from center in object radii (aspect handled via pixels).
                float r = length((uv - centerUV) * _ScaledScreenParams.xy) / radiusPixels;
                if (r >= _LensRadius)
                {
                    if (_DebugFootprint > 0.5) return half4(0.0, 0.25, 0.0, 1.0);
                    discard;
                }

                // Skip pixels of excluded materials or of anything between the hole and the camera.
                if (IsExcluded(uv)) discard;
                float foregroundDepth = centerDepth - _ForegroundTolerance * radiusWS;
                float softness = max(_ForegroundSoftness * radiusWS, 1e-3);
                float behind = saturate((SceneEyeDepth(uv) - foregroundDepth) / softness);
                if (behind <= 0.0) discard;

                // Pull the sample toward the center: sample = c + (x - c)*(1 - pull), pull = t / (1 + t),
                // t = (E/r)^n. Magnification 1/(1 - pull) = 1 + t grows continuously up to the center
                // (a capped pull would give a flat, undistorted magnifier plateau).
                float t = pow(max(_EinsteinRadius, 0.0) / max(r, 1e-3), _LensSharpness);
                float edgeFade = 1.0 - smoothstep(_LensRadius * 0.35, _LensRadius, r);
                float pull = t / (1.0 + t) * edgeFade * _LensStrength * behind;

                // If the sample lands on a foreground or excluded object, pull weaker (otherwise its edge
                // smears across the lens), falling back to the undistorted pixel.
                float2 sampleUV = uv;
                UNITY_UNROLL
                for (int i = 0; i < 3; i++)
                {
                    float2 candidateUV = centerUV + (uv - centerUV) * (1.0 - pull);
                    if (SceneEyeDepth(candidateUV) > foregroundDepth && !IsExcluded(candidateUV))
                    {
                        sampleUV = candidateUV;
                        break;
                    }
                    pull *= 0.5;
                }

                // Point: bilinear blurs the magnifier at 360p; pixel steps are the image's native look.
                half3 color = SAMPLE_TEXTURE2D_LOD(_BlackHoleGrabTexture, sampler_PointClamp, sampleUV, 0).rgb;
                if (_DebugFootprint > 0.5) color = lerp(color, half3(0.0, 1.0, 0.0), 0.25);
                return half4(color, 1.0);
            }
            ENDHLSL
        }

        // ── ShadowCaster ────────────────────────────────────────────────────────────────
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct ShadowAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct ShadowVaryings
            {
                float4 positionCS : SV_POSITION;
            };

            ShadowVaryings ShadowVert(ShadowAttributes input)
            {
                ShadowVaryings output;
                UNITY_SETUP_INSTANCE_ID(input);

                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 lightDirectionWS = normalize(_LightPosition - positionWS);
            #else
                float3 lightDirectionWS = _LightDirection;
            #endif
                output.positionCS = ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS)));
                return output;
            }

            half4 ShadowFrag(ShadowVaryings input) : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }
    }

    Fallback Off
    CustomEditor "Avgurenok.Editor.BlackHoleShaderGUI"
}
