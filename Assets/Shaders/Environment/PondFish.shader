// Fish swimming under the lake surface.
//
// The lake (Jannah/Environment/Lake Water) is a transparent surface that colours the water by a BAKED
// depth map, not by what is actually under it: over the deep middle it lays its band colour on at ~78%
// opacity. An ordinary opaque fish is drawn before the water, ends up in the opaque texture the lake
// refracts, and gets buried under that band colour, so it is close to invisible.
//
// This shader draws the fish just after the lake instead and does the "under water" look itself, from
// the fish's own depth below the surface:
//   * the fish loses colour and is tinted towards the water colour, more the deeper it swims;
//   * it is laid over the already-drawn water with an alpha that drops with depth, and drops further
//     at low viewing angles where the surface mostly reflects, so the water's ripples, glints and band
//     colour still read on top of it;
//   * its outline sways with a slow refraction wobble, as if seen through the moving surface;
//   * a soft caustic shimmer plays over its back.
// When the main camera itself is under the water (UnderwaterEffect sets _UnderwaterWeight) the tint and
// fade are dropped: the water fog the effect swaps in does that job from the inside.
//
// No depth texture is used (mobile has none). A depth-only pass runs first so the fish's own fins and body
// sort correctly against each other despite the alpha blend.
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
            "RenderType" = "Transparent"
            // Lake Water is Transparent-10: draw straight after it.
            "Queue" = "Transparent-5"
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
            positionWS.xz += w * (_WobbleAmount / 1.5) * above;
            return positionWS;
        }
        ENDHLSL

        // Depth only, so the colour pass below keeps just the nearest surface of each fish.
        Pass
        {
            Name "FishDepth"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma vertex vertDepth
            #pragma fragment fragDepth

            struct A { float4 positionOS : POSITION; };
            struct V { float4 positionCS : SV_POSITION; };

            V vertDepth(A v)
            {
                V o;
                o.positionCS = TransformWorldToHClip(RefractionWobble(TransformObjectToWorld(v.positionOS.xyz)));
                return o;
            }

            half4 fragDepth(V i) : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "PondFish"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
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
                half above = 1.0 - _UnderwaterWeight;
                half depth01 = saturate((_WaterLevel - i.positionWS.y) / max(_TintDepth, 0.01));
                // Water swallows colour first: wash the fish out towards its own brightness...
                half grey = dot(col, half3(0.299, 0.587, 0.114));
                col = lerp(col, grey.xxx, _Desaturate * above);
                // ...then lay the water's own colour over it, more the deeper it swims.
                half3 water = lerp(_ShallowWater.rgb, _DeepWater.rgb, depth01) * saturate(sun.color + SampleSH(half3(0, 1, 0)));
                col = lerp(col, water, lerp(_MinTint, _MaxTint, depth01) * above);

                // Opacity: drops with depth, and again at low viewing angles where the surface
                // mostly reflects the sky.
                float3 V = normalize(_WorldSpaceCameraPos - i.positionWS);
                half fresnel = pow(1.0 - saturate(abs(V.y)), _FresnelPower);
                half alpha = lerp(_SurfaceAlpha, _DeepAlpha, depth01) * (1.0 - fresnel * _FresnelFade);
                alpha = lerp(1.0, alpha, above) * albedo.a;

                // Under water the fog is the water itself: let it apply in full.
                col = lerp(col, MixFog(col, i.fogFactor), lerp(_FogInfluence, 1.0, _UnderwaterWeight));
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
