// The solid sea of clouds under the floating islands: one opaque sheet of billows, built by
// JikrArea1CloudBuilder. Opaque means every pixel is shaded once, where a sea of transparent cloud
// cards shades it five to ten times over.
//
// The mesh carries the big billows; one tiling texture (two lookups) carries the small lobes.
// Vertex colour: R = openness (0 in the creases), G = island shadow, B = small-lobe strength.
Shader "Jannah/Environment/Cloud Sea"
{
    Properties
    {
        [NoScaleOffset] _LobeMap ("Lobes (RG slope, B height)", 2D) = "gray" {}
        _LobeScale ("Lobe Tiles (per metre: big, small)", Vector) = (0.022, 0.061, 0, 0)
        _LobeStrength ("Lobe Strength (big, small)", Vector) = (0.75, 0.4, 0, 0)

        _LitColor ("Sunlit", Color) = (1, 0.985, 0.95, 1)
        _ShadeColor ("Shade", Color) = (0.5, 0.66, 0.92, 1)
        _DeepColor ("Creases", Color) = (0.32, 0.5, 0.84, 1)
        _HorizonColor ("Horizon", Color) = (0.86, 0.93, 1, 1)
        _Wrap ("Light Wrap", Range(0, 1)) = 0.12
        _IslandShadow ("Island Shadow", Range(0, 1)) = 0.5
        _EdgeSoft ("Silhouette Softness", Range(0, 1)) = 0.35
        _Haze ("Haze (start, end metres)", Vector) = (260, 1500, 0, 0)
        _Swell ("Swell (metres, speed, per metre)", Vector) = (0.9, 0.22, 0.045, 0)
        _Drift ("Lobe Drift (metres per second)", Float) = 0.5
    }

    SubShader
    {
        // After the islands, so whatever they hide is never shaded.
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry+50" "RenderPipeline" = "UniversalPipeline" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        TEXTURE2D(_LobeMap);
        SAMPLER(sampler_LobeMap);

        CBUFFER_START(UnityPerMaterial)
            float4 _LobeScale;
            float4 _LobeStrength;
            half4 _LitColor;
            half4 _ShadeColor;
            half4 _DeepColor;
            half4 _HorizonColor;
            float _Wrap;
            float _IslandShadow;
            float _EdgeSoft;
            float4 _Haze;
            float4 _Swell;
            float _Drift;
        CBUFFER_END

        float3 SwellWS(float3 p)
        {
            float t = _Time.y * _Swell.y, k = _Swell.z;
            p.y += (sin(t + p.x * k + p.z * k * 0.6) + sin(t * 1.4 - p.x * k * 0.7 + p.z * k * 1.3)) * 0.5 * _Swell.x;
            return p;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardUnlit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 normalOS : NORMAL;
                half4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 uv : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                half4 color : TEXCOORD2;    // rgb as in the mesh, a = haze
                float3 viewWS : TEXCOORD3;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                float3 p = SwellWS(TransformObjectToWorld(v.positionOS));
                o.positionCS = TransformWorldToHClip(p);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.viewWS = GetCameraPositionWS() - p;
                float drift = _Time.y * _Drift;
                o.uv.xy = (p.xz + drift) * _LobeScale.x;
                o.uv.zw = (float2(p.x * 0.8 - p.z * 0.6, p.x * 0.6 + p.z * 0.8) - drift) * _LobeScale.y;
                float haze = saturate((length(o.viewWS) - _Haze.x) / max(1, _Haze.y - _Haze.x));
                o.color = half4(v.color.rgb, 1 - (1 - haze) * (1 - haze));
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half3 a = SAMPLE_TEXTURE2D(_LobeMap, sampler_LobeMap, i.uv.xy).rgb;
                half3 b = SAMPLE_TEXTURE2D(_LobeMap, sampler_LobeMap, i.uv.zw).rgb;
                half detail = i.color.b;
                half2 slope = ((a.rg - 0.5h) * _LobeStrength.x + (b.rg - 0.5h) * _LobeStrength.y) * 2 * detail;

                half3 N0 = normalize(i.normalWS);
                half3 N = normalize(N0 + half3(slope.x, 0, slope.y));
                half3 V = normalize(i.viewWS);
                Light sun = GetMainLight();

                half lit = saturate((dot(N, sun.direction) + _Wrap) / (1 + _Wrap));
                lit = lit * lit * (3 - 2 * lit);
                lit *= 1 - i.color.g * _IslandShadow;

                half open = saturate(i.color.r + (a.b * 0.6h + b.b * 0.4h - 0.5h) * 0.7h * detail);
                half3 shade = lerp(_DeepColor.rgb, _ShadeColor.rgb, open);
                half3 col = lerp(shade, _LitColor.rgb, lit * (0.35h + 0.65h * open));

                // Vapour is thin at a billow's outline: let it melt into what lies behind it.
                half edge = 1 - saturate(dot(N0, V));
                edge *= edge; edge *= edge;
                col = lerp(col, _HorizonColor.rgb, saturate(edge * _EdgeSoft + i.color.a));
                return half4(col, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 vert(float3 positionOS : POSITION) : SV_POSITION
            {
                return TransformWorldToHClip(SwellWS(TransformObjectToWorld(positionOS)));
            }
            half frag() : SV_Target { return 0; }
            ENDHLSL
        }
    }

    Fallback Off
}
