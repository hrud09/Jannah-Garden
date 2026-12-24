// Soft glowing dot for particles (light motes, pollen, fireflies): additive, procedural (no texture),
// colour and fade from the particle's vertex colour. Cheap enough for mobile.
Shader "Jannah/Environment/Glow Particle"
{
    Properties
    {
        _Intensity("Intensity", Range(0, 4)) = 1.2
        _Core("Core Sharpness", Range(1, 8)) = 3
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent+60" "IgnoreProjector" = "True" "PreviewType" = "Plane" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half _Intensity;
                half _Core;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half4 color : TEXCOORD1; half fogFactor : TEXCOORD2; };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.uv = input.uv;
                o.color = input.color;
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half r = length(input.uv * 2.0 - 1.0);
                half glow = saturate(1.0 - r);
                glow = pow(glow, _Core) + 0.35 * glow * glow;
                half fogVis = 1.0;
                #if defined(FOG_LINEAR) || defined(FOG_EXP) || defined(FOG_EXP2)
                    fogVis = saturate(ComputeFogIntensity(input.fogFactor));
                #endif
                half a = glow * input.color.a * _Intensity * fogVis;
                return half4(input.color.rgb * a, 0);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
