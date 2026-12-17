// Background forest: 2D tree sprites (baked from the Spring Isles trees into one atlas) on camera-facing
// upright quads, merged into one mesh (built by JannahGardenSpringBuilder > Far Lands).
// Each quad's four vertices all sit at the tree's base; TEXCOORD1 holds the corner offset in metres, and
// the vertex shader turns the quad toward the camera around the vertical axis, so one draw call covers
// thousands of trees at 2 triangles each. Alpha-tested (the atlas keeps coverage in its mips), lighting is
// baked into the sprites, haze matches the Far Lands ground. Depth from FarLandsDepth.hlsl.
Shader "Jannah/Environment/Far Lands Trees"
{
    Properties
    {
        [MainTexture] _BaseMap ("Tree Atlas", 2D) = "white" {}
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5
        _Brightness ("Brightness", Range(0, 2)) = 1
        _HazeColor ("Haze (Horizon) Colour", Color) = (0.62, 0.79, 0.93, 1)
        _HazeStart ("Haze Start (m)", Float) = 120
        _HazeHalfDistance ("Haze Half Distance (m)", Float) = 1400
        _MaxHaze ("Max Haze", Range(0, 1)) = 0.85
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry+45" "RenderType" = "TransparentCutout" "IgnoreProjector" = "True" }

        Pass
        {
            Name "FarTrees"
            Tags { "LightMode" = "UniversalForward" }
            ZWrite On
            ZTest LEqual
            Cull Off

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
                half _Cutoff;
                half _Brightness;
                half4 _HazeColor;
                float _HazeStart;
                float _HazeHalfDistance;
                half _MaxHaze;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;   // tree base
                float2 uv : TEXCOORD0;          // atlas
                float2 corner : TEXCOORD1;      // offset from the base in metres (x sideways, y up)
                half4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half4 color : TEXCOORD1;        // rgb tint * light, a = haze
            };

            Varyings vert(Attributes input)
            {
                Varyings o = (Varyings)0;
                float3 baseWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 toTree = baseWS - _WorldSpaceCameraPos;
                toTree.y = 0;
                float3 right = normalize(cross(float3(0, 1, 0), toTree + float3(1e-4, 0, 0)));
                float3 positionWS = baseWS + right * input.corner.x + float3(0, input.corner.y, 0);
                o.positionCS = FarLandsClipPos(positionWS);
                o.uv = input.uv;
                // Baked sprite lighting, scaled by how bright the sun and sky are now vs the bake (white sun).
                Light sun = GetMainLight();
                half3 light = saturate(sun.color * 0.7 + SampleSH(half3(0, 1, 0)) * 0.45);
                o.color = half4(input.color.rgb * light * _Brightness, FarLandsHaze(positionWS, _HazeStart, _HazeHalfDistance, _MaxHaze));
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half4 tex = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv);
                clip(tex.a - _Cutoff);
                half3 col = tex.rgb * i.color.rgb;
                return half4(lerp(col, _HazeColor.rgb, i.color.a), 1);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
