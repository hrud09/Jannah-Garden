// Soft additive god rays. Each shaft is a strip whose vertices all sit on its axis; the vertex
// shader spreads them sideways perpendicular to both the axis and the view direction (an axial
// billboard), so a shaft never turns edge-on whichever way the camera looks.
//
// NORMAL: the shaft's axis direction (world). UV0: x = side (0..1), y = 0 at the source .. 1 at the end.
// UV1: x = half width in metres at the source, y = half width at the end.
Shader "Jannah/Environment/Light Shaft"
{
    Properties
    {
        _Color ("Colour", Color) = (1, 0.9, 0.65, 1)
        _Intensity ("Intensity", Range(0, 2)) = 0.22
        [NoScaleOffset] _NoiseTex ("Shimmer Noise", 2D) = "gray" {}
        _Shimmer ("Shimmer", Range(0, 1)) = 0.45
        _ShimmerSpeed ("Shimmer Speed", Float) = 0.02
        _NearFade ("Near Fade (zero at x, full at y)", Vector) = (10, 40, 0, 0)
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent+10"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Blend One One
        ZWrite Off
        Cull Off

        Pass
        {
            Name "ForwardUnlit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_NoiseTex);
            SAMPLER(sampler_NoiseTex);

            CBUFFER_START(UnityPerMaterial)
                half4  _Color;
                float  _Intensity;
                float  _Shimmer;
                float  _ShimmerSpeed;
                float4 _NearFade;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv0 : TEXCOORD0;
                float2 uv1 : TEXCOORD1;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float fade : TEXCOORD1;
            };

            Varyings vert(Attributes input)
            {
                Varyings o;
                float3 axisWS = normalize(TransformObjectToWorldDir(input.normalOS));
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 viewDir = normalize(GetCameraPositionWS() - positionWS);
                float3 side = normalize(cross(axisWS, viewDir));
                float halfWidth = lerp(input.uv1.x, input.uv1.y, input.uv0.y);
                positionWS += side * (input.uv0.x * 2.0 - 1.0) * halfWidth;

                o.positionCS = TransformWorldToHClip(positionWS);
                o.uv = input.uv0;
                float dist = length(GetCameraPositionWS() - positionWS);
                o.fade = saturate((dist - _NearFade.x) / max(0.001, _NearFade.y - _NearFade.x));
                return o;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float across = 1.0 - abs(input.uv.x * 2.0 - 1.0);
                across = across * across * (3.0 - 2.0 * across);
                float along = smoothstep(0.0, 0.15, input.uv.y) * (1.0 - smoothstep(0.35, 1.0, input.uv.y));
                half n = SAMPLE_TEXTURE2D(_NoiseTex, sampler_NoiseTex, float2(input.uv.x * 0.6 + _Time.y * _ShimmerSpeed, input.uv.y * 0.2)).r;
                half shimmer = lerp(1.0, n * 1.6, _Shimmer);
                half a = across * along * shimmer * input.fade * _Intensity;
                return half4(_Color.rgb * a, 0);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
