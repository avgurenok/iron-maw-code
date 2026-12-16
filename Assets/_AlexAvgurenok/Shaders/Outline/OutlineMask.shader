// Silhouette mask for OutlineRendererFeature, two channels of one RG8 texture:
//   R = WorldMarkDirector distant marks (pass 0): tested against CAMERA depth, so items behind walls
//       are excluded. Writes the mark's own alpha so each fades independently.
//   G = InteractionPredictor aimed item (pass 1): NO depth test; for an item two meters away an
//       outline through a wall edge reads better than a clipped one.
//
//   B/A = anomalous Remnants (pass 2): depth-tested; B = alpha, A = color slot of the curse.
//
// One channel per system so a SINGLE fullscreen pass reads every mask with one RGBA sample.
Shader "Hidden/IRON MAW/Outline Mask"
{
    HLSLINCLUDE
    // WebGL2 ceiling. No keywords: one variant per API.
    #pragma target 3.5

    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
    #include "../PSX/PSXCommon.hlsl"

    // Globals, not material properties: CommandBuffer.DrawRenderer has no MaterialPropertyBlock
    // overload, and commands run in order, so the feature sets these before each silhouette.
    float _IronMawMarkAlpha;
    float _IronMawMarkSnap;   // _SnapStrength of the item's material
    float _IronMawMarkSlot;   // anomaly color slot, (index + 0.5) / 8

    float4 Vert(float3 positionOS : POSITION) : SV_POSITION
    {
        // Same vertex snapping as PSX Lit (PSXTransformWorldToHClip); without it the mask would be
        // off by a pixel from the drawn item, which at 360p is very visible on small objects.
        float3 positionWS = TransformObjectToWorld(positionOS);
        return PSXSnapClipPositionStrength(PSXWorldToHClipCameraRelative(positionWS), _IronMawMarkSnap);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }

        Pass
        {
            Name "WorldMarkMask"

            // ZWrite Off is required: this is the camera depth that everything after us reads.
            // Offset covers compiler differences: the same vertex math in two shaders may differ
            // in the last depth bit, which would punch holes in the silhouette. Constant bias only:
            // a slope-scaled factor grows at grazing angles (a ladder seen along a wall) and pulled
            // silhouettes in FRONT of the wall, leaking dots through it. WorldMarkDirector also
            // line-of-sight culls marks, so this is the second layer.
            ZWrite Off
            ZTest LEqual
            Offset 0, -1
            Cull Off
            ColorMask R
            Blend Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            half4 Frag() : SV_Target
            {
                return half4(_IronMawMarkAlpha, 0, 0, 0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "AimMask"

            // Depth is bound (shared target with pass 0) but neither tested nor written.
            // Outline strength lives in the composite; this is a pure binary silhouette.
            ZWrite Off
            ZTest Always
            Cull Off
            ColorMask G
            Blend Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            half4 Frag() : SV_Target
            {
                return half4(0, 1, 0, 0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "AnomalyMask"

            // Cursed Remnants (B = alpha, A = color slot). Depth-tested like the marks: walls and trees hide them.
            ZWrite Off
            ZTest LEqual
            Offset 0, -1
            Cull Off
            ColorMask BA
            Blend Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            half4 Frag() : SV_Target
            {
                return half4(0, 0, _IronMawMarkAlpha, _IronMawMarkSlot);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
