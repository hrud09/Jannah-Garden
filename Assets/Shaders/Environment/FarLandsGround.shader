// The land around the playable terrain: a ring of sector meshes from the terrain edge out to the mountains
// (built by JannahGardenFarLands, culled per sector by FarLandsCuller). Mobile-cheap: one texture (the
// terrain's own grass, world-projected at the terrain layer's tile size), colour from vertex colours
// (meadow, forest floor, rock), wrapped Lambert from the main light + sky ambient, aerial haze toward the
// horizon colour. No shadows, no extra passes.
// SEAM: TEXCOORD0.x is 1 at the terrain edge, fading to 0 outward. There the shader lights like URP
// Terrain/Lit (plain Lambert, full SH ambient) with an edge tint that the builder calibrates by rendering
// the real terrain material next to this one: _SeamTint where the terrain draws full shading, _SeamTintFar
// beyond its basemap distance. So the terrain runs into the ring without a visible edge, then eases into
// the stylised far-land look.
// Depth comes from FarLandsDepth.hlsl, so the 170 m mobile far plane never cuts it and it always stays
// behind the playable area.
Shader "Jannah/Environment/Far Lands Ground"
{
    Properties
    {
        [MainTexture] _BaseMap ("Ground Texture (world projected)", 2D) = "white" {}
        _TileSize ("Texture Tile Size (m)", Float) = 12
        [MainColor] _Tint ("Tint", Color) = (1, 1, 1, 1)
        _HazeColor ("Haze (Horizon) Colour", Color) = (0.62, 0.79, 0.93, 1)
        _HazeStart ("Haze Start (m)", Float) = 120
        _HazeHalfDistance ("Haze Half Distance (m)", Float) = 1400
        _MaxHaze ("Max Haze", Range(0, 1)) = 0.85
        _LightWrap ("Light Wrap", Range(0, 1)) = 0.45
        _Ambient ("Sky Ambient", Range(0, 2)) = 0.85
        _SeamTint ("Terrain Edge Tint (near, full terrain shading)", Color) = (1.16, 1.2, 0.97, 1)
        _SeamTintFar ("Terrain Edge Tint (far, terrain basemap)", Color) = (1.16, 1.2, 0.97, 1)
        _SeamSwitchDistance ("Terrain Basemap Distance (m)", Float) = 70
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry+40" "RenderType" = "Opaque" "IgnoreProjector" = "True" }

        Pass
        {
            Name "FarLands"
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
                float _TileSize;
                half4 _Tint;
                half4 _HazeColor;
                float _HazeStart;
                float _HazeHalfDistance;
                half _MaxHaze;
                half _LightWrap;
                half _Ambient;
                half4 _SeamTint;
                half4 _SeamTintFar;
                float _SeamSwitchDistance;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;      // x = seam (1 at the terrain edge)
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 uvHaze : TEXCOORD0;  // xy world-projected uv, z haze, w seam
                half4 normalWS : TEXCOORD1; // xyz normal, w = 1 where the terrain beside it draws its far basemap
                half4 color : TEXCOORD2;    // rgb albedo multiplier, a = how much of the texture shows (rock = flat colour)
            };

            Varyings vert(Attributes input)
            {
                Varyings o = (Varyings)0;
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = FarLandsClipPos(positionWS);
                o.uvHaze = float4(positionWS.xz / max(0.01, _TileSize), FarLandsHaze(positionWS, _HazeStart, _HazeHalfDistance, _MaxHaze), input.uv.x);
                float viewDistance = distance(positionWS, _WorldSpaceCameraPos);
                o.normalWS = half4(TransformObjectToWorldNormal(input.normalOS), saturate((viewDistance - _SeamSwitchDistance) * 0.1 + 0.5));
                o.color = input.color;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half seam = (half)i.uvHaze.w;
                half3 seamTint = lerp(_SeamTint.rgb, _SeamTintFar.rgb, i.normalWS.w);
                half3 tex = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uvHaze.xy).rgb * lerp(_Tint.rgb, seamTint, seam);
                half3 albedo = lerp(half3(1, 1, 1), tex, i.color.a) * i.color.rgb;
                half3 n = normalize(i.normalWS.xyz);
                Light sun = GetMainLight();
                half wrap = _LightWrap * (1.0h - seam);
                half ndl = saturate((dot(n, sun.direction) + wrap) / (1.0h + wrap));
                half3 col = albedo * (sun.color * ndl + SampleSH(n) * lerp(_Ambient, 1.0h, seam));
                return half4(lerp(col, _HazeColor.rgb, (half)i.uvHaze.z), 1);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
