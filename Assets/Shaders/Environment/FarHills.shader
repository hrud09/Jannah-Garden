// Rolling forested foothills beyond the Outer Garden terrain, continuing the land out toward the distant
// mountain ranges (OuterGardenRainforestBuilder.BuildFarRing).
// Never far-clipped: uses the project's FarLandsDepth.hlsl like "Skyline Mountains", so the ring and the
// mountains behind it share one depth range. Haze grows with distance using the scene's own linear-fog range,
// so where the ring meets the terrain edge both are equally hazy (no seam), and it is capped below full so the
// far ridges still read as hills against the sky.
Shader "Jannah/Environment/Far Hills"
{
    Properties
    {
        _BaseMap ("Ground Texture", 2D) = "white" {}
        _TextureSize ("Texture Size (m)", Float) = 40
        _Tint ("Tint", Color) = (0.55, 0.7, 0.45, 1)
        _HazeColor ("Haze Colour", Color) = (0.78, 0.84, 0.8, 1)
        _HazeStart ("Haze Start (m)", Float) = 40
        _HazeEnd ("Haze End (m)", Float) = 380
        _MaxHaze ("Max Haze", Range(0, 1)) = 0.88
        _LightWrap ("Light Wrap", Range(0, 1)) = 0.4
        _Ambient ("Sky Ambient", Range(0, 2)) = 0.9
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry+40" "RenderType" = "Opaque" "IgnoreProjector" = "True" }

        Pass
        {
            Name "FarHills"
            Tags { "LightMode" = "UniversalForward" }
            ZWrite On
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "FarLandsDepth.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float _TextureSize;
                half4 _Tint;
                half4 _HazeColor;
                float _HazeStart;
                float _HazeEnd;
                half _MaxHaze;
                half _LightWrap;
                half _Ambient;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
            };

            Varyings vert(Attributes input)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = FarLandsClipPos(o.positionWS);
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                // Two scales of the texture so the far ridges do not show an obvious repeat.
                half3 a = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.positionWS.xz / _TextureSize).rgb;
                half3 b = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.positionWS.xz / (_TextureSize * 7.3)).rgb;
                half3 albedo = (a * 0.6 + b * 0.4) * _Tint.rgb;
                half3 n = normalize(i.normalWS);
                Light sun = GetMainLight();
                half ndl = saturate((dot(n, sun.direction) + _LightWrap) / (1.0 + _LightWrap));
                half3 col = albedo * (sun.color * ndl + SampleSH(n) * _Ambient);

                float dist = distance(GetCameraPositionWS(), i.positionWS);
                half haze = saturate((dist - _HazeStart) / max(1.0, _HazeEnd - _HazeStart)) * _MaxHaze;
                // Further still (kilometres), let the ridges keep melting toward the horizon colour.
                haze = max(haze, saturate((dist - 1200.0) / 3000.0) * 0.93);
                col = lerp(col, _HazeColor.rgb, haze);
                return half4(col, 1);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
