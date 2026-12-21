// Fish swimming under the lake surface.
//
// The fish are drawn as ordinary opaque geometry BEFORE the lake (Jannah/Environment/Lake Water), so
// they end up in the opaque texture the lake refracts. The lake then gives the natural "seen through
// water" look: a blurred, rippling refraction that loses colour and turns bluer with depth, with the
// surface's reflection hiding them at low viewing angles.
//
// This shader only adds a light touch of its own: wrapped lighting, a caustic shimmer on the back,
// a little desaturation/tint by depth, and a small vertex sway. When the camera is submerged
// (UnderwaterEffect sets _UnderwaterWeight) the tint and sway are dropped: the underwater fog
// does that job. The opacity/fresnel properties are kept for material compatibility.
Shader "Jannah/Environment/Pond Fish"
{
    Properties
    {
        _BaseMap ("Albedo", 2D) = "white" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)

        [Header(Water)]
        _WaterLevel ("Water Level (world Y)", Float) = 3.94
        _ShallowWater ("Water Colour Near Surface", Color) = (0.18, 0.66, 0.78, 1)
        _DeepWater ("Water Colour At Tint Depth", Color) = (0.08, 0.40, 0.66, 1)
        _TintDepth ("Tint Depth (m)", Range(0.1, 4)) = 1.0
        _MinTint ("Water Tint Just Under Surface", Range(0, 1)) = 0.4
        _MaxTint ("Water Tint At Tint Depth", Range(0, 1)) = 0.72
        _Desaturate ("Colour Loss", Range(0, 1)) = 0.45
        _SurfaceAlpha ("Opacity Just Under Surface", Range(0, 1)) = 0.72
        _DeepAlpha ("Opacity At Tint Depth", Range(0, 1)) = 0.38
        // Viewed at a low angle the surface reflects more and hides more of what is under it.
        _FresnelPower ("Surface Reflection Falloff", Range(0.5, 8)) = 2.5
        _FresnelFade ("Surface Reflection Hides Fish", Range(0, 1)) = 0.85

        [Header(Refraction Wobble)]
        _WobbleAmount ("Wobble (m)", Range(0, 0.15)) = 0.05
        _WobbleScale ("Wobble Wavelength (m)", Float) = 0.9
        _WobbleSpeed ("Wobble Speed", Float) = 1.6

        [Header(Light)]
        _Wrap ("Light Wrap", Range(0, 1)) = 0.5
        _CausticStrength ("Caustic Shimmer", Range(0, 1)) = 0.35
        _CausticScale ("Caustic Scale (m)", Float) = 0.6
        _FogInfluence ("Scene Fog Influence", Range(0, 1)) = 0.8
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            // Drawn with the opaques, BEFORE the lake, so the fish land in the opaque texture and the
            // Lake Water shader shows them through its blurred, wobbling, depth-tinted refraction.
            "Queue" = "Geometry+10"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

        TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _Color;
            float _WaterLevel;
            half4 _ShallowWater;
            half4 _DeepWater;
            half _TintDepth;
            half _MinTint;
            half _MaxTint;
            half _Desaturate;
            half _SurfaceAlpha;
            half _DeepAlpha;
            half _FresnelPower;
            half _FresnelFade;
            float _WobbleAmount;
            float _WobbleScale;
            float _WobbleSpeed;
            half _Wrap;
            half _CausticStrength;
            float _CausticScale;
            half _FogInfluence;
        CBUFFER_END

        // Set globally by UnderwaterEffect: 0 above water, 1 with the camera submerged.
        half _UnderwaterWeight;

        // Seen through moving ripples, things under water swim and sway sideways. Nudge the fish's
        // vertices in the surface plane by a slow travelling wave (both passes, so depth matches colour).
        float3 RefractionWobble(float3 positionWS)
        {
            float above = 1.0 - _UnderwaterWeight;
            float2 q = positionWS.xz / max(_WobbleScale, 0.05);
            float t = _Time.y * _WobbleSpeed;
            float2 w = float2(sin(q.y * 1.7 + t) + 0.5 * sin(q.x * 2.9 - t * 1.3),
                              sin(q.x * 1.9 - t * 0.9) + 0.5 * sin(q.y * 2.3 + t * 1.6));
            positionWS.xz += w * (_WobbleAmount / 1.5) * above * 0.3;
            return positionWS;
        }
        ENDHLSL

        Pass
        {
            Name "PondFish"
            Tags { "LightMode" = "UniversalForward" }
            ZWrite On
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                half3 normalWS    : TEXCOORD2;
                half fogFactor    : TEXCOORD3;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                float3 positionWS = RefractionWobble(TransformObjectToWorld(v.positionOS.xyz));
                o.positionCS = TransformWorldToHClip(positionWS);
                o.positionWS = positionWS;
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.uv = TRANSFORM_TEX(v.uv, _BaseMap);
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half4 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv) * _Color;
                half3 N = normalize(i.normalWS);

                // ---- Light: wrapped sun + ambient (no shadows; the fish are small and moving) ----
                Light sun = GetMainLight();
                half ndl = saturate((dot(N, sun.direction) + _Wrap) / (1.0 + _Wrap));
                half3 light = sun.color * ndl + SampleSH(N);

                // ---- Caustic shimmer on surfaces facing up ---------------------------------------
                float t = _Time.y;
                float2 q = i.positionWS.xz / max(_CausticScale, 0.05);
                half c = sin(q.x * 2.1 + t * 1.7) * sin(q.y * 1.7 - t * 1.3)
                       + sin((q.x + q.y) * 1.3 + t * 2.3) * 0.5;
                c = saturate(c * 0.5 + 0.1);
                light += sun.color * c * c * _CausticStrength * saturate(N.y);

                half3 col = albedo.rgb * light;

                // ---- Water between the fish and the surface --------------------------------------
                // Above water the lake surface now tints, blurs and absorbs the fish itself, so only a
                // light touch of the water look is baked in here (keeps the fish readable under it).
                half above = (1.0 - _UnderwaterWeight) * 0.4;
                half depth01 = saturate((_WaterLevel - i.positionWS.y) / max(_TintDepth, 0.01));
                // Water swallows colour first: wash the fish out towards its own brightness...
                half grey = dot(col, half3(0.299, 0.587, 0.114));
                col = lerp(col, grey.xxx, _Desaturate * above);
                // ...then lay the water's own colour over it, more the deeper it swims.
                half3 water = lerp(_ShallowWater.rgb, _DeepWater.rgb, depth01) * saturate(sun.color + SampleSH(half3(0, 1, 0)));
                col = lerp(col, water, lerp(_MinTint, _MaxTint, depth01) * above);


                // Under water the fog is the water itself: let it apply in full.
                col = lerp(col, MixFog(col, i.fogFactor), lerp(_FogInfluence, 1.0, _UnderwaterWeight));
                return half4(col, 1.0);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
