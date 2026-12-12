// Distant mountain landscapes for the horizon (the ToonScapes Spring Isles background tiles), drawn so a
// short camera far plane can never cut them.
//
// Why a custom shader: the ranges are kilometres away, but on phones MobileEnvironmentOptimizer pulls the
// camera far plane in to ~170 m, so with a normal shader they would simply be clipped. The vertex keeps its
// true screen position and only its depth is remapped (FarLandsDepth.hlsl): never far-clipped, still
// correctly ordered against each other and against the Far Lands foothills and tree cards in front of them,
// and always behind every terrain, tree and building inside the far plane. The skybox fills what is left.
// Cost: a few thousand triangles per tile, one texture, no shadow / depth passes.
// Shading is a soft wrapped Lambert from the main light plus sky ambient, then aerial-perspective haze
// toward the horizon colour (more toward the base so the ranges melt into the sky) instead of scene fog.
// Orthographic cameras (the minimap) skip them.
Shader "Jannah/Environment/Skyline Mountains"
{
    Properties
    {
        [MainTexture] _BaseMap ("Albedo", 2D) = "white" {}
        [MainColor] _Tint ("Tint", Color) = (1, 1, 1, 1)
        _HazeColor ("Haze (Horizon) Colour", Color) = (0.70, 0.85, 0.97, 1)
        _Haze ("Haze", Range(0, 1)) = 0.35
        _BaseHaze ("Extra Haze Toward the Base", Range(0, 1)) = 0.45
        _BaseY ("Base Height (world m)", Float) = 0
        _BaseFadeHeight ("Base Haze Height (m)", Float) = 400
        _LightWrap ("Light Wrap", Range(0, 1)) = 0.5
        _Ambient ("Sky Ambient", Range(0, 2)) = 0.8
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry+50" "RenderType" = "Opaque" "IgnoreProjector" = "True" "PreviewType" = "Plane" }

        Pass
        {
            Name "Skyline"
            Tags { "LightMode" = "UniversalForward" }
            ZWrite On
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "FarLandsDepth.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _Tint;
                half4 _HazeColor;
                half _Haze;
                half _BaseHaze;
                float _BaseY;
                float _BaseFadeHeight;
                half _LightWrap;
                half _Ambient;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                float heightWS : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes input)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                // Never far-clipped; depth shared with the Far Lands ground and tree cards (see FarLandsDepth.hlsl)
                // so foothills in front correctly hide the mountains' feet.
                o.positionCS = FarLandsClipPos(positionWS);
                o.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                o.heightWS = positionWS.y;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half3 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).rgb * _Tint.rgb;
                half3 n = normalize(i.normalWS);
                Light sun = GetMainLight();
                half ndl = saturate((dot(n, sun.direction) + _LightWrap) / (1.0 + _LightWrap));
                half3 ambient = SampleSH(n) * _Ambient;
                half3 col = albedo * (sun.color * ndl + ambient);

                half h = saturate((i.heightWS - _BaseY) / max(1.0, _BaseFadeHeight));
                half haze = saturate(_Haze + _BaseHaze * (1.0 - h) * (1.0 - h));
                col = lerp(col, _HazeColor.rgb, haze);
                return half4(col, 1);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
