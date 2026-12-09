// Waterfalls pouring off the cloud islands into the cloud sea.
//
// A curved ribbon mesh (built by CloudGardenBuilder) with streaks scrolled down it from the shared
// cloud noise texture. No depth texture is needed (the mobile pipeline has none): the top hides
// inside a cloud billow and the bottom dissolves into spray before it reaches the cloud sea.
//
// UV0: x = across the ribbon (0..1), y = distance down the fall in metres.
// UV1: x = normalised distance down the fall (0 at the lip, 1 at the end).
Shader "Jannah/Environment/Sky Waterfall"
{
    Properties
    {
        [NoScaleOffset] _NoiseTex ("Streak Noise", 2D) = "gray" {}
        _Color ("Water", Color) = (0.86, 0.95, 1.0, 1)
        _DeepColor ("Water Shadow", Color) = (0.55, 0.74, 0.95, 1)
        _FoamColor ("Foam", Color) = (1, 1, 1, 1)
        _Speed ("Fall Speed (m/s)", Float) = 7
        _StreakTiling ("Streak Tiling (across, per metre down)", Vector) = (2.2, 0.035, 0, 0)
        _Opacity ("Opacity", Range(0, 2)) = 1.1
        _EdgeSoftness ("Edge Softness", Range(0.01, 0.5)) = 0.22
        _DissolveStart ("Dissolve Start", Range(0, 1)) = 0.55
        _FogInfluence ("Fog Influence", Range(0, 1)) = 0.6
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Cull Off

        Pass
        {
            Name "ForwardUnlit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_NoiseTex);
            SAMPLER(sampler_NoiseTex);

            CBUFFER_START(UnityPerMaterial)
                half4  _Color;
                half4  _DeepColor;
                half4  _FoamColor;
                float  _Speed;
                float4 _StreakTiling;
                float  _Opacity;
                float  _EdgeSoftness;
                float  _DissolveStart;
                float  _FogInfluence;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv0 : TEXCOORD0;
                float2 uv1 : TEXCOORD1;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 uv : TEXCOORD0; // x across, y metres down, z normalised down
                float fogFactor : TEXCOORD1;
            };

            Varyings vert(Attributes input)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.uv = float3(input.uv0, input.uv1.x);
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float across = input.uv.x;
                float down = input.uv.y;
                float t = input.uv.z;

                // Two streak layers at different speeds: long stretched noise scrolled down.
                float2 uvA = float2(across * _StreakTiling.x, (down - _Time.y * _Speed) * _StreakTiling.y);
                float2 uvB = float2(across * _StreakTiling.x * 1.7 + 0.31, (down - _Time.y * _Speed * 1.35) * _StreakTiling.y * 1.6);
                half a = SAMPLE_TEXTURE2D(_NoiseTex, sampler_NoiseTex, uvA).r;
                half b = SAMPLE_TEXTURE2D(_NoiseTex, sampler_NoiseTex, uvB).g;
                half streak = saturate(a * 0.65 + b * 0.6);

                // Ragged sides: the edge falloff is pushed in and out by the streaks.
                float edge = min(across, 1.0 - across);
                half side = smoothstep(0.0, _EdgeSoftness, edge + (streak - 0.5) * 0.12);

                // Lip fades in over the first metre; the lower part breaks up into spray.
                half lip = saturate(down * 1.2);
                half dissolve = 1.0 - smoothstep(_DissolveStart, 1.0, t + (0.5 - streak) * 0.35);

                half3 col = lerp(_DeepColor.rgb, _Color.rgb, streak);
                col = lerp(col, _FoamColor.rgb, smoothstep(0.62, 0.9, streak) * 0.8 + smoothstep(0.4, 1.0, t) * 0.35);

                half alpha = saturate(_Opacity * side * lip * dissolve * (0.45 + 0.55 * streak));
                col = lerp(col, MixFog(col, input.fogFactor), _FogInfluence);
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
