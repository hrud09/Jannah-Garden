// Glowing outline for treasure-box reward pieces (Editor/TreasureBoxPuzzlePieceBuilder makes one
// material per source material). Inverted hull: back faces pushed out along the normal by a constant
// on-screen width, drawn flat in a bright pulsing colour behind the piece. For alpha-cut leaves it
// samples the source texture with a lower cutoff, so the outline follows the leaf shapes rather than
// the card quads. No fog and no depth texture, to fit the mobile URP setup.
Shader "Jannah/TreasurePieceOutline"
{
    Properties
    {
        [HDR] _OutlineColor ("Outline Color", Color) = (1.6, 1.25, 0.45, 1)
        _OutlineWidth ("Outline Width (screen)", Range(0, 0.05)) = 0.012
        _PulseSpeed ("Pulse Speed", Float) = 3
        _PulseAmount ("Pulse Amount", Range(0, 1)) = 0.35
        _Fade ("Fade", Range(0, 1)) = 1
        _BaseMap ("Alpha Source", 2D) = "white" {}
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.2
        [Toggle(_ALPHATEST_ON)] _AlphaClip ("Alpha Clip", Float) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry+10" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "Outline"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull Front
            ZWrite On

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma shader_feature_local _ALPHATEST_ON
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _OutlineColor;
                float _OutlineWidth;
                float _PulseSpeed;
                float _PulseAmount;
                float _Fade;
                float4 _BaseMap_ST;
                float _Cutoff;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

            Varyings vert (Attributes v)
            {
                Varyings o;
                float4 cs = TransformObjectToHClip(v.positionOS.xyz);
                float3 nWS = TransformObjectToWorldNormal(v.normalOS);
                float2 nCS = normalize(mul((float3x3)UNITY_MATRIX_VP, nWS).xy + 1e-5);
                // Aspect-correct, distance-independent width; scaled by _Fade so it can grow/shrink with the piece.
                nCS.x *= _ScreenParams.y / _ScreenParams.x;
                cs.xy += nCS * _OutlineWidth * _Fade * cs.w * 2.0;
                o.positionCS = cs;
                o.uv = TRANSFORM_TEX(v.uv, _BaseMap);
                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                #if defined(_ALPHATEST_ON)
                    clip(SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).a - _Cutoff);
                #endif
                float pulse = 1.0 + _PulseAmount * sin(_Time.y * _PulseSpeed);
                return half4(_OutlineColor.rgb * pulse, 1);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
