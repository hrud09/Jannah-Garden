// Soft mist / spray / rain for the Outer Garden V2 (misty rainforest gorge). Alpha-blended, unlit-ish:
// texture x vertex colour x tint, lit by a little of the ambient so it sits in the scene's grey light.
//  * Fades out close to the camera (_NearFade), so a mist puff the player floats into never fills the screen.
//  * Fades out in the distance into the fog colour instead of drawing a pale shape on top of it.
// No soft-particle depth fade (the mobile pipeline has no depth texture): the builder keeps puffs off the ground.
Shader "Jannah/Environment/Mist Particle"
{
    Properties
    {
        _BaseMap ("Texture", 2D) = "white" {}
        _Tint ("Tint", Color) = (1, 1, 1, 1)
        _Opacity ("Opacity", Range(0, 2)) = 1
        _NearFade ("Near Fade (zero at x m, full at y m)", Vector) = (1.5, 6, 0, 0)
        _AmbientMix ("Ambient Light Mix", Range(0, 1)) = 0.35
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent+10"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
            "PreviewType" = "Plane"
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

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _Tint;
                half _Opacity;
                float4 _NearFade;
                half _AmbientMix;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
                float fogFactor : TEXCOORD1;
            };

            Varyings vert(Attributes input)
            {
                Varyings o;
                float3 ws = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(ws);
                float dist = distance(ws, _WorldSpaceCameraPos.xyz);
                half near = saturate((dist - _NearFade.x) / max(0.01, _NearFade.y - _NearFade.x));
                // Ambient tint: grey-green under an overcast sky, not glowing white.
                half3 amb = max(unity_AmbientSky.rgb, unity_AmbientEquator.rgb);
                half3 light = lerp(half3(1, 1, 1), saturate(amb * 1.6), _AmbientMix);
                o.color = input.color * _Tint;
                o.color.rgb *= light;
                o.color.a *= near * _Opacity;
                o.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 frag(Varyings input) : SV_Target
            {
                half4 c = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv) * input.color;
                // Dissolve into the fog: a far puff becomes fog-coloured AND fainter.
                half fogKeep = ComputeFogIntensity(input.fogFactor);
                c.rgb = MixFog(c.rgb, input.fogFactor);
                c.a *= lerp(0.35, 1.0, fogKeep);
                return c;
            }
            ENDHLSL
        }
    }

    Fallback Off
}
