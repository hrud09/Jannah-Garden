// Leaves that give off light. The glow is in the colour itself (no HDR or bloom needed: the phone tier has neither);
// the haze round the canopy and the light on the grass are drawn by "Jannah/Environment/Glow Aura".
// The trunk sway is the one in SNB_Nature_URP, so the leaves stay on their branches. Used by JikrArea1TreeGlowBuilder.
Shader "Jannah/Environment/Glow Leaves"
{
    Properties
    {
        _BaseMap("Leaf Texture (alpha = shape)", 2D) = "white" {}
        _Cutoff("Alpha Cutoff", Range(0, 1)) = 0.5
        [HDR] _DeepColor("Deep Glow", Color) = (0.1, 0.3, 1, 1)
        [HDR] _HotColor("Hot Glow", Color) = (0.7, 0.9, 1, 1)
        _TexDetail("Leaf Texture Detail", Range(0, 1)) = 0.5
        _Pulse("Breathing", Range(0, 0.5)) = 0.1
        _PulseSpeed("Breathing Speed", Float) = 0.9
        _WindTrunkAmplitude("Wind Trunk Amplitude", Range(0, 1)) = 0
        _WindTrunkSpeed("Wind Trunk Speed", Range(0, 1)) = 0.3
        _Flutter("Leaf Flutter", Range(0, 0.2)) = 0.04
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "TransparentCutout" "Queue" = "AlphaTest" }
        Cull Off

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _DeepColor, _HotColor;
            half _Cutoff, _TexDetail, _Pulse;
            float _PulseSpeed, _WindTrunkAmplitude, _WindTrunkSpeed, _Flutter;
        CBUFFER_END
        TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float2 uv : TEXCOORD0;
            float4 color : COLOR;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        float3 LeafPosition(Attributes i)
        {
            float t = _Time.y * 2.0 * _WindTrunkSpeed;
            float3 p = i.positionOS.xyz + float3(sin(t), 0, 0.5 * cos(t)) * (_WindTrunkAmplitude * i.color.b);
            float3 w = TransformObjectToWorld(i.positionOS.xyz);
            return p + i.normalOS * (_Flutter * sin(dot(w, float3(1.7, 2.3, 1.1)) + _Time.y * 1.6));
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half2 glow : TEXCOORD1; half fog : TEXCOORD2; };

            Varyings Vert(Attributes i)
            {
                UNITY_SETUP_INSTANCE_ID(i);
                Varyings o;
                float3 w = TransformObjectToWorld(LeafPosition(i));
                o.positionCS = TransformWorldToHClip(w);
                o.uv = TRANSFORM_TEX(i.uv, _BaseMap);
                half3 n = TransformObjectToWorldNormal(i.normalOS);
                // Brighter where the canopy faces the sun, so its shape still reads, with slow patches of light moving through.
                half lit = dot(n, normalize(_MainLightPosition.xyz)) * 0.5 + 0.5;
                float patches = sin(w.x * 0.9 + _Time.y * 0.7) * sin(w.y * 0.8 - _Time.y * 0.5) * sin(w.z * 0.9 + _Time.y * 0.6);
                float leaf = sin(dot(w, float3(5.1, 7.3, 4.7))) * sin(dot(w, float3(-6.3, 3.9, 5.7))); // leaf to leaf
                o.glow.x = saturate(0.8 * lit + 0.25 * patches + 0.4 * leaf + 0.08);
                o.glow.y = 1.0 + _Pulse * sin(_Time.y * _PulseSpeed + dot(w.xz, float2(0.05, 0.07)));
                o.fog = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                half4 tex = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv);
                clip(tex.a - _Cutoff);
                half lum = dot(tex.rgb, half3(0.35, 0.5, 0.15));
                half heat = saturate(i.glow.x + (sqrt(lum) - 0.75) * _TexDetail);
                half3 c = lerp(_DeepColor.rgb, _HotColor.rgb, heat * heat) * i.glow.y;
                return half4(MixFog(c, i.fog), 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ColorMask 0
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };
            Varyings Vert(Attributes i)
            {
                UNITY_SETUP_INSTANCE_ID(i);
                Varyings o;
                float3 w = TransformObjectToWorld(LeafPosition(i));
                o.positionCS = ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(w, TransformObjectToWorldNormal(i.normalOS), _LightDirection)));
                o.uv = TRANSFORM_TEX(i.uv, _BaseMap);
                return o;
            }
            half4 Frag(Varyings i) : SV_Target { clip(SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).a - _Cutoff); return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };
            Varyings Vert(Attributes i)
            {
                UNITY_SETUP_INSTANCE_ID(i);
                Varyings o;
                o.positionCS = TransformObjectToHClip(LeafPosition(i));
                o.uv = TRANSFORM_TEX(i.uv, _BaseMap);
                return o;
            }
            half Frag(Varyings i) : SV_Target { clip(SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).a - _Cutoff); return i.positionCS.z; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float3 n : TEXCOORD1; };
            Varyings Vert(Attributes i)
            {
                UNITY_SETUP_INSTANCE_ID(i);
                Varyings o;
                o.positionCS = TransformObjectToHClip(LeafPosition(i));
                o.uv = TRANSFORM_TEX(i.uv, _BaseMap);
                o.n = TransformObjectToWorldNormal(i.normalOS);
                return o;
            }
            half4 Frag(Varyings i, half facing : VFACE) : SV_Target
            {
                clip(SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).a - _Cutoff);
                return half4(normalize(i.n) * (facing > 0 ? 1.0 : -1.0), 0);
            }
            ENDHLSL
        }
    }
    FallBack Off
}