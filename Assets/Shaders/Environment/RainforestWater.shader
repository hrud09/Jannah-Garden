// Cheap rainforest stream / pond water for mobile: no depth or opaque texture needed.
// Colour comes from vertex colour A (0 = shore, 1 = deep, baked by the builder from the terrain depth),
// two scrolling normal samples give ripples, plus fresnel sky tint and a sun glint. Fog applied.
Shader "Jannah/Environment/Rainforest Water"
{
    Properties
    {
        _ShallowColor("Shallow Color", Color) = (0.32, 0.55, 0.45, 0.55)
        _DeepColor("Deep Color", Color) = (0.05, 0.22, 0.2, 0.9)
        _SkyColor("Sky Reflection Color", Color) = (0.65, 0.8, 0.85, 1)
        [Normal] _NormalMap("Ripple Normal Map", 2D) = "bump" {}
        _NormalScale("Ripple Size (m)", Float) = 6
        _NormalStrength("Ripple Strength", Range(0, 1)) = 0.35
        _FlowSpeed("Flow Speed", Vector) = (0.03, 0.02, -0.02, 0.025)
        _Glint("Sun Glint", Range(0, 4)) = 1.2
        _Fresnel("Fresnel Power", Range(0.5, 8)) = 3
        _ReflectionStrength("Sky Reflection Strength", Range(0, 1)) = 0.6
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent-10" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Back

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _ShallowColor;
                half4 _DeepColor;
                half4 _SkyColor;
                float4 _NormalMap_ST;
                float _NormalScale;
                half _NormalStrength;
                float4 _FlowSpeed;
                half _Glint;
                half _Fresnel;
                half _ReflectionStrength;
            CBUFFER_END
            TEXTURE2D(_NormalMap); SAMPLER(sampler_NormalMap);

            struct Attributes { float4 positionOS : POSITION; half4 color : COLOR; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half depth : TEXCOORD1;
                half fogFactor : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.depth = input.color.a;
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 uv = input.positionWS.xz / _NormalScale;
                half3 n1 = UnpackNormal(SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, uv + _Time.y * _FlowSpeed.xy));
                half3 n2 = UnpackNormal(SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, uv * 1.7 + _Time.y * _FlowSpeed.zw));
                half2 slope = (n1.xy + n2.xy) * _NormalStrength;
                half3 normalWS = normalize(half3(slope.x, 1.0, slope.y));

                half3 viewDir = GetWorldSpaceNormalizeViewDir(input.positionWS);
                half4 water = lerp(_ShallowColor, _DeepColor, saturate(input.depth));
                Light mainLight = GetMainLight();
                half3 lit = water.rgb * (mainLight.color * saturate(dot(normalWS, mainLight.direction) * 0.5 + 0.5) * 0.8 + SampleSH(half3(0, 1, 0)) * 0.6);

                half fres = pow(1.0 - saturate(dot(normalWS, viewDir)), _Fresnel);
                lit = lerp(lit, _SkyColor.rgb * mainLight.color, fres * _ReflectionStrength);
                half3 h = normalize(mainLight.direction + viewDir);
                lit += mainLight.color * pow(saturate(dot(normalWS, h)), 96.0) * _Glint;

                half alpha = saturate(water.a + fres * 0.3);
                lit = MixFog(lit, input.fogFactor);
                return half4(lit, alpha);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
