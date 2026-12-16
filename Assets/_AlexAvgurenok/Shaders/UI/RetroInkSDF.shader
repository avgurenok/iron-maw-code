// TMP Mobile Distance Field reduced to face only (paper ink needs no outline/underlay), plus the retro menu look
// (RetroUI.cginc): glyph quads snap to the text cell, the SDF is read once per cell, and the edge is a dithered
// band, so letters come out blocky at about half the native resolution but stay readable.
// Used through Materials&Textures/_ui/PaperInk_Retro.mat; world-space paper keeps PaperInk_VGA8 (TMP SDF).
Shader "IRON MAW/UI/Retro Ink SDF"
{
Properties
{
    _FaceColor          ("Face Color", Color) = (1,1,1,1)
    _FaceDilate         ("Face Dilate", Range(-1,1)) = 0

    [Header(Retro)]
    _RetroSnapScale     ("Glyph Snap Cell (x RetroGrid pixel)", Range(0.25, 2)) = 0.5
    _RetroSampleScale   ("Glyph Cell (x RetroGrid pixel)", Range(0.25, 2)) = 0.5
    _RetroDitherScale   ("Dither Cell (x RetroGrid pixel)", Range(0.25, 2)) = 0.5
    _RetroInkSoftness   ("Edge Band (0 = hard, 1 = one cell)", Range(0, 2)) = 0
    _RetroInkDilate     ("Glyph Dilate (cells)", Range(0, 1)) = 0.3
    _RetroColorLevels   ("Color Levels", Range(2, 32)) = 32
    _RetroAlphaLevels   ("Alpha Levels", Range(2, 32)) = 16
    _RetroDarkKnee ("Dark Knee (sRGB luma, dither fades below)", Range(0, 0.5)) = 0.2

    // Read by TMP on the C# side (padding, ratios); outline/underlay are not drawn.
    _OutlineColor       ("Outline Color", Color) = (0,0,0,1)
    _OutlineWidth       ("Outline Thickness", Range(0,1)) = 0
    _OutlineSoftness    ("Outline Softness", Range(0,1)) = 0
    _UnderlayColor      ("Border Color", Color) = (0,0,0,0)
    _UnderlayOffsetX    ("Border OffsetX", Range(-1,1)) = 0
    _UnderlayOffsetY    ("Border OffsetY", Range(-1,1)) = 0
    _UnderlayDilate     ("Border Dilate", Range(-1,1)) = 0
    _UnderlaySoftness   ("Border Softness", Range(0,1)) = 0

    _WeightNormal       ("Weight Normal", float) = 0
    _WeightBold         ("Weight Bold", float) = .5

    _ShaderFlags        ("Flags", float) = 0
    _ScaleRatioA        ("Scale RatioA", float) = 1
    _ScaleRatioB        ("Scale RatioB", float) = 1
    _ScaleRatioC        ("Scale RatioC", float) = 1

    _MainTex            ("Font Atlas", 2D) = "white" {}
    _TextureWidth       ("Texture Width", float) = 512
    _TextureHeight      ("Texture Height", float) = 512
    _GradientScale      ("Gradient Scale", float) = 5
    _ScaleX             ("Scale X", float) = 1
    _ScaleY             ("Scale Y", float) = 1
    _PerspectiveFilter  ("Perspective Correction", Range(0, 1)) = 0.875
    _Sharpness          ("Sharpness", Range(-1,1)) = 0

    _VertexOffsetX      ("Vertex OffsetX", float) = 0
    _VertexOffsetY      ("Vertex OffsetY", float) = 0

    _ClipRect           ("Clip Rect", vector) = (-32767, -32767, 32767, 32767)
    _MaskSoftnessX      ("Mask SoftnessX", float) = 0
    _MaskSoftnessY      ("Mask SoftnessY", float) = 0

    _StencilComp        ("Stencil Comparison", Float) = 8
    _Stencil            ("Stencil ID", Float) = 0
    _StencilOp          ("Stencil Operation", Float) = 0
    _StencilWriteMask   ("Stencil Write Mask", Float) = 255
    _StencilReadMask    ("Stencil Read Mask", Float) = 255

    _CullMode           ("Cull Mode", Float) = 0
    _ColorMask          ("Color Mask", Float) = 15
}

SubShader
{
    Tags
    {
        "Queue"="Transparent"
        "IgnoreProjector"="True"
        "RenderType"="Transparent"
    }

    Stencil
    {
        Ref [_Stencil]
        Comp [_StencilComp]
        Pass [_StencilOp]
        ReadMask [_StencilReadMask]
        WriteMask [_StencilWriteMask]
    }

    Cull [_CullMode]
    ZWrite Off
    Lighting Off
    Fog { Mode Off }
    ZTest [unity_GUIZTestMode]
    Blend One OneMinusSrcAlpha
    ColorMask [_ColorMask]

    Pass
    {
        CGPROGRAM
        #pragma vertex VertShader
        #pragma fragment PixShader
        #pragma target 3.5

        #pragma multi_compile __ UNITY_UI_CLIP_RECT
        #pragma multi_compile __ UNITY_UI_ALPHACLIP

        #include "UnityCG.cginc"
        #include "UnityUI.cginc"
        #include "Assets/TextMesh Pro/Shaders/TMPro_Properties.cginc"
        #include "RetroUI.cginc"

        struct vertex_t
        {
            UNITY_VERTEX_INPUT_INSTANCE_ID
            float4 vertex    : POSITION;
            float3 normal    : NORMAL;
            fixed4 color     : COLOR;
            float4 texcoord0 : TEXCOORD0;
            float2 texcoord1 : TEXCOORD1;
            uint vertexId    : SV_VertexID;
        };

        struct pixel_t
        {
            UNITY_VERTEX_INPUT_INSTANCE_ID
            UNITY_VERTEX_OUTPUT_STEREO
            float4 vertex    : SV_POSITION;
            fixed4 faceColor : COLOR;      // straight alpha
            float4 texcoord0 : TEXCOORD0;  // atlas uv, mask uv
            half2 param      : TEXCOORD1;  // SDF scale per target pixel, bias
            half4 mask       : TEXCOORD2;
            float2 pixel     : TEXCOORD3;
        };

        float _UIMaskSoftnessX;
        float _UIMaskSoftnessY;
        int _UIVertexColorAlwaysGammaSpace;
        float _RetroSnapScale;
        float _RetroSampleScale;
        float _RetroDitherScale;
        float _RetroInkSoftness;
        float _RetroInkDilate;
        float _RetroColorLevels;
        float _RetroAlphaLevels;
        float _RetroDarkKnee;

        pixel_t VertShader(vertex_t input)
        {
            pixel_t output;

            UNITY_INITIALIZE_OUTPUT(pixel_t, output);
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_TRANSFER_INSTANCE_ID(input, output);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

            float bold = step(input.texcoord0.w, 0);

            float4 vert = input.vertex;
            vert.x += _VertexOffsetX;
            vert.y += _VertexOffsetY;
            float4 vPosition = UnityObjectToClipPos(vert);

            float2 pixelSize = vPosition.w;
            pixelSize /= float2(_ScaleX, _ScaleY) * abs(mul((float2x2)UNITY_MATRIX_P, _ScreenParams.xy));

            float scale = rsqrt(dot(pixelSize, pixelSize));
            scale *= abs(input.texcoord0.w) * _GradientScale * (_Sharpness + 1);

            float weight = lerp(_WeightNormal, _WeightBold, bold) / 4.0;
            weight = (weight + _FaceDilate) * _ScaleRatioA * 0.5;
            float bias = (0.5 - weight) * scale - 0.5;

            if (_UIVertexColorAlwaysGammaSpace && !IsGammaSpace())
            {
                input.color.rgb = UIGammaToLinear(input.color.rgb);
            }

            float4 clampedRect = clamp(_ClipRect, -2e10, 2e10);
            float2 maskUV = (vert.xy - clampedRect.xy) / (clampedRect.zw - clampedRect.xy);

            // Snap after the SDF scale is known: the scale must follow the real glyph size, not the snapped one.
            // TMP parks unused quads at the local origin (TMP_MeshInfo.ClearUnusedVertices zeroes positions only, so a
            // text that got shorter keeps the old glyph's UVs and color there; never-used ones have w = 0). Snapping
            // would floor/ceil that zero-size quad into a whole cell: a stray ink-colored pixel at the text pivot
            // (middle of the field), only after the text shrank. Leave them degenerate.
            bool parked = input.texcoord0.w == 0 || all(input.vertex.xyz == 0);
            if (!parked)
                vPosition = RetroSnapVertex(vPosition, input.vertexId, RetroCell(_RetroSnapScale));

            output.vertex = vPosition;
            output.pixel = RetroClipToPixel(vPosition);
            output.faceColor = input.color * _FaceColor;
            output.texcoord0 = float4(input.texcoord0.x, input.texcoord0.y, maskUV.x, maskUV.y);
            output.param = half2(scale, bias);

            const half2 maskSoftness = half2(max(_UIMaskSoftnessX, _MaskSoftnessX), max(_UIMaskSoftnessY, _MaskSoftnessY));
            output.mask = half4(vert.xy * 2 - clampedRect.xy - clampedRect.zw, 0.25 / (0.25 * maskSoftness + pixelSize.xy));
            return output;
        }

        fixed4 PixShader(pixel_t input) : SV_Target
        {
            UNITY_SETUP_INSTANCE_ID(input);

            float cell = RetroCell(_RetroSampleScale);
            float2 uv = RetroCellUV(input.texcoord0.xy, input.pixel, cell);
            half d = tex2Dgrad(_MainTex, uv, ddx(input.texcoord0.xy), ddy(input.texcoord0.xy)).a * input.param.x;

            // One read per cell drops strokes thinner than a cell (VGA8 at 28 px = 1.75 px strokes): dilate the
            // glyph by a part of a cell so a cell lights up when the stroke covers a fair share of it.
            // Softness widens the edge band toward a cell, so border cells go to the alpha dither.
            half band = lerp(1.0, cell, _RetroInkSoftness);
            half coverage = saturate((d - input.param.y - 0.5 + _RetroInkDilate * cell) / band + 0.5);
            half4 c = half4(input.faceColor.rgb, input.faceColor.a * coverage);

            #if UNITY_UI_CLIP_RECT
            half2 m = saturate((_ClipRect.zw - _ClipRect.xy - abs(input.mask.xy)) * input.mask.zw);
            c.a *= m.x * m.y;
            #endif

            c = RetroDither(c, input.pixel, RetroCell(_RetroDitherScale), _RetroColorLevels, _RetroAlphaLevels, _RetroDarkKnee);

            #if UNITY_UI_ALPHACLIP
            clip(c.a - 0.001);
            #endif

            c.rgb *= c.a;
            return c;
        }
        ENDCG
    }
}


}
