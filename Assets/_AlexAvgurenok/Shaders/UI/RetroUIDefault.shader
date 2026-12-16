// UI/Default with the retro menu look (RetroUI.cginc): snapped quads, cell-sampled textures, ordered dither.
// Used by paper menu / pause / loading Images and RawImages through Materials&Textures/_ui/UI_Retro.mat.
Shader "IRON MAW/UI/Retro Default"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)

        [Header(Retro)]
        _RetroSnapScale ("Edge Snap Cell (x RetroGrid pixel)", Range(0.25, 2)) = 0.5
        _RetroSampleScale ("Texture Cell (x RetroGrid pixel)", Range(0.25, 2)) = 1
        _RetroDitherScale ("Dither Cell (x RetroGrid pixel)", Range(0.25, 2)) = 1
        _RetroColorLevels ("Color Levels", Range(2, 32)) = 8
        _RetroAlphaLevels ("Alpha Levels", Range(2, 32)) = 4
        [Toggle] _RetroCellClip ("Cell-rasterized edges (needs RetroCellQuad)", Float) = 0
        _RetroClipScale ("Edge Cell (x RetroGrid pixel)", Range(0.25, 4)) = 1
        _RetroDarkKnee ("Dark Knee (sRGB luma, dither fades below)", Range(0, 0.5)) = 0.2

        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255

        _ColorMask ("Color Mask", Float) = 15

        [Toggle(UNITY_UI_ALPHACLIP)] _UseUIAlphaClip ("Use Alpha Clip", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "Queue"="Transparent"
            "IgnoreProjector"="True"
            "RenderType"="Transparent"
            "PreviewType"="Plane"
            "CanUseSpriteAtlas"="True"
        }

        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend One OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            Name "Default"
        CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            // SV_VertexID + tex2Dgrad: GLES3 / WebGL2 level.
            #pragma target 3.5

            #include "UnityCG.cginc"
            #include "UnityUI.cginc"
            #include "RetroUI.cginc"

            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #pragma multi_compile_local _ UNITY_UI_ALPHACLIP

            struct appdata_t
            {
                float4 vertex   : POSITION;
                float4 color    : COLOR;
                float2 texcoord : TEXCOORD0;
                float2 local    : TEXCOORD1;   // RetroCellQuad: 0..1 inside the quad
                uint vertexId   : SV_VertexID;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 vertex   : SV_POSITION;
                fixed4 color    : COLOR;
                float2 texcoord : TEXCOORD0;
                float4 worldPosition : TEXCOORD1;
                float4 mask : TEXCOORD2;
                float2 pixel : TEXCOORD3;
                float2 local : TEXCOORD4;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            sampler2D _MainTex;
            fixed4 _Color;
            fixed4 _TextureSampleAdd;
            float4 _ClipRect;
            float4 _MainTex_ST;
            float _UIMaskSoftnessX;
            float _UIMaskSoftnessY;
            int _UIVertexColorAlwaysGammaSpace;
            float _RetroSnapScale;
            float _RetroSampleScale;
            float _RetroDitherScale;
            float _RetroColorLevels;
            float _RetroAlphaLevels;
            float _RetroDarkKnee;
            float _RetroCellClip;
            float _RetroClipScale;

            v2f vert(appdata_t v)
            {
                v2f OUT;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                float4 vPosition = UnityObjectToClipPos(v.vertex);
                // Cell-clipped quads arrive already grown by RetroCellQuad; the clip makes the edge.
                if (_RetroCellClip < 0.5) vPosition = RetroSnapVertex(vPosition, v.vertexId, RetroCell(_RetroSnapScale));
                OUT.local = v.local;
                OUT.worldPosition = v.vertex;
                OUT.vertex = vPosition;
                OUT.pixel = RetroClipToPixel(vPosition);

                float2 pixelSize = vPosition.w;
                pixelSize /= float2(1, 1) * abs(mul((float2x2)UNITY_MATRIX_P, _ScreenParams.xy));

                float4 clampedRect = clamp(_ClipRect, -2e10, 2e10);
                OUT.texcoord = TRANSFORM_TEX(v.texcoord.xy, _MainTex);
                OUT.mask = float4(v.vertex.xy * 2 - clampedRect.xy - clampedRect.zw, 0.25 / (0.25 * half2(_UIMaskSoftnessX, _UIMaskSoftnessY) + abs(pixelSize.xy)));

                if (_UIVertexColorAlwaysGammaSpace && !IsGammaSpace())
                {
                    v.color.rgb = UIGammaToLinear(v.color.rgb);
                }
                OUT.color = v.color * _Color;
                return OUT;
            }

            fixed4 frag(v2f IN) : SV_Target
            {
                // Round the alpha the way UI/Default does (fixes some precision artefacts on mobile).
                const half alphaPrecision = half(0xff);
                const half invAlphaPrecision = half(1.0 / alphaPrecision);
                IN.color.a = round(IN.color.a * alphaPrecision) * invAlphaPrecision;

                // Whole cells in or out: a tilted sheet edge becomes a coarse staircase. Derivatives outside the branch.
                float clipCell = RetroCell(_RetroClipScale);
                float2 localCell = RetroCellUV(IN.local, IN.pixel, clipCell);
                // A cell center right on the edge (1080p: raised card 6 px from the top = a 4 px cell's middle) flipped
                // in/out between 2x2 pixel quads on float noise, leaving a half cell. 5% of a cell of slack keeps ties in.
                float2 slack = (abs(ddx(IN.local)) + abs(ddy(IN.local))) * clipCell * 0.05;
                if (_RetroCellClip > 0.5 && RetroUIEnabled() && (any(localCell < -slack) || any(localCell > 1.0 + slack))) discard;

                float2 uvCell = RetroCellUV(IN.texcoord, IN.pixel, RetroCell(_RetroSampleScale));
                half4 color = IN.color * (tex2Dgrad(_MainTex, uvCell, ddx(IN.texcoord), ddy(IN.texcoord)) + _TextureSampleAdd);

                #ifdef UNITY_UI_CLIP_RECT
                half2 m = saturate((_ClipRect.zw - _ClipRect.xy - abs(IN.mask.xy)) * IN.mask.zw);
                color.a *= m.x * m.y;
                #endif

                color = RetroDither(color, IN.pixel, RetroCell(_RetroDitherScale), _RetroColorLevels, _RetroAlphaLevels, _RetroDarkKnee);

                #ifdef UNITY_UI_ALPHACLIP
                clip (color.a - 0.001);
                #endif

                color.rgb *= color.a;
                return color;
            }
        ENDCG
        }
    }
}
