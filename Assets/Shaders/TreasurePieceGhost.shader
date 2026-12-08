// Ghost render for the not-yet-earned parts of a treasure-box reward (Editor/TreasureBoxPuzzlePieceBuilder
// makes one material per source material). The whole reward model is always shown; the parts the player
// has not unlocked yet are drawn with this instead of their real material, so the silhouette reads but the
// colour is clearly held back. Unlit transparent with a fresnel rim so the form stays legible from any
// angle, alpha-cut sources (leaf cards) keep their leaf shapes. No fog and no depth texture, to fit the
// mobile URP setup. _Fade is driven per-renderer by TreasurePieceReveal so ghosts fade with the showcase.
Shader "Jannah/TreasurePieceGhost"
{
    Properties
    {
        [HDR] _GhostColor ("Ghost Color", Color) = (0.72, 0.86, 1.0, 1)
        [HDR] _RimColor ("Rim Color", Color) = (1.0, 0.95, 0.75, 1)
        _Opacity ("Opacity", Range(0, 1)) = 0.3
        _RimPower ("Rim Power", Range(0.5, 8)) = 2.5
        _RimStrength ("Rim Strength", Range(0, 2)) = 0.45
        _PulseSpeed ("Pulse Speed", Float) = 1.6
        _PulseAmount ("Pulse Amount", Range(0, 1)) = 0.18
        _Fade ("Fade", Range(0, 1)) = 1
        _BaseMap ("Alpha Source", 2D) = "white" {}
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5
        [Toggle(_ALPHATEST_ON)] _AlphaClip ("Alpha Clip", Float) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "Ghost"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            // Straight alpha, not additive: a canopy is thousands of alpha-cut leaf cards, and adding
            // light per card blew the whole crown out to flat white instead of reading as a ghost.
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma shader_feature_local _ALPHATEST_ON
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _GhostColor;
                float4 _RimColor;
                float _Opacity;
                float _RimPower;
                float _RimStrength;
                float _PulseSpeed;
                float _PulseAmount;
                float _Fade;
                float4 _BaseMap_ST;
                float _Cutoff;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float2 uv : TEXCOORD0; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float3 viewWS : TEXCOORD2;
            };

            Varyings vert (Attributes v)
            {
                Varyings o;
                float3 posWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(posWS);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.viewWS = GetWorldSpaceViewDir(posWS);
                o.uv = TRANSFORM_TEX(v.uv, _BaseMap);
                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                #if defined(_ALPHATEST_ON)
                    clip(SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).a - _Cutoff);
                #endif
                float3 n = normalize(i.normalWS);
                float3 v = normalize(i.viewWS);
                // Two-sided rim: thin shells read as glass from either facing.
                float ndv = saturate(abs(dot(n, v)));
                float rim = pow(1.0 - ndv, _RimPower) * _RimStrength;
                float pulse = 1.0 + _PulseAmount * sin(_Time.y * _PulseSpeed);
                // Colour is the ghost tint lifted towards the rim colour at grazing angles, kept under 1
                // so overlapping cards stay readable as depth instead of stacking into a white mass.
                float3 col = lerp(_GhostColor.rgb, _RimColor.rgb, saturate(rim));
                float a = saturate(_Opacity + rim * 0.35) * pulse * _Fade;
                return half4(col * pulse, a);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
