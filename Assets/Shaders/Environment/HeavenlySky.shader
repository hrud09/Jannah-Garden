// Pastel gradient sky for the Cloud Garden: blue zenith, soft powder-blue sky, warm peach horizon,
// a golden sun glow and faint cirrus streaks. One noise fetch per pixel and no loops - far cheaper
// than the procedural skybox, and it is drawn only where nothing opaque covers it.
//
// The glow direction is a material property, not the scene's light: the key light comes from over
// the camera's shoulder so the clouds facing the viewer are sunlit, while the glow (and the light
// shafts) sit in the upper right of the hero view as in the reference painting.
Shader "Jannah/Environment/Heavenly Sky"
{
    Properties
    {
        _ZenithColor ("Zenith", Color) = (0.40, 0.60, 0.90, 1)
        _SkyColor ("Sky", Color) = (0.66, 0.79, 0.96, 1)
        _HorizonColor ("Horizon", Color) = (1.00, 0.91, 0.80, 1)
        _BelowColor ("Below Horizon", Color) = (0.93, 0.90, 0.92, 1)
        _HorizonWidth ("Horizon Band Width", Range(0.02, 0.6)) = 0.22
        _ZenithStart ("Zenith Blend Start", Range(0, 1)) = 0.25

        [Header(Sun Glow)]
        _GlowDirection ("Glow Direction (world, toward glow)", Vector) = (0.45, 0.35, 0.82, 0)
        _GlowColor ("Glow Colour", Color) = (1.0, 0.86, 0.55, 1)
        _GlowTightness ("Core Tightness", Range(1, 2000)) = 140
        _GlowStrength ("Core Strength", Range(0, 4)) = 1.4
        _HaloTightness ("Halo Tightness", Range(1, 64)) = 5
        _HaloStrength ("Halo Strength", Range(0, 2)) = 0.55

        [Header(Cirrus)]
        [NoScaleOffset] _CloudNoise ("Cirrus Noise", 2D) = "black" {}
        _CirrusScale ("Cirrus Scale", Float) = 0.35
        _CirrusStrength ("Cirrus Strength", Range(0, 1)) = 0.35
        _CirrusColor ("Cirrus Colour", Color) = (1, 0.97, 0.93, 1)
        _CirrusSpeed ("Cirrus Drift", Float) = 0.003
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Background"
            "RenderType" = "Background"
            "PreviewType" = "Skybox"
            "RenderPipeline" = "UniversalPipeline"
        }

        Cull Off
        ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_CloudNoise);
            SAMPLER(sampler_CloudNoise);

            CBUFFER_START(UnityPerMaterial)
                half4  _ZenithColor;
                half4  _SkyColor;
                half4  _HorizonColor;
                half4  _BelowColor;
                float  _HorizonWidth;
                float  _ZenithStart;
                float4 _GlowDirection;
                half4  _GlowColor;
                float  _GlowTightness;
                float  _GlowStrength;
                float  _HaloTightness;
                float  _HaloStrength;
                float  _CirrusScale;
                float  _CirrusStrength;
                half4  _CirrusColor;
                float  _CirrusSpeed;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 dir : TEXCOORD0; };

            Varyings vert(Attributes input)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.dir = input.positionOS.xyz;
                return o;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float3 d = normalize(input.dir);
                float y = d.y;

                half3 col = lerp(_HorizonColor.rgb, _SkyColor.rgb, smoothstep(0.0, _HorizonWidth, y));
                col = lerp(col, _ZenithColor.rgb, smoothstep(_ZenithStart, 1.0, y));
                col = lerp(col, _BelowColor.rgb, smoothstep(0.0, -0.25, y));

                float3 g = normalize(_GlowDirection.xyz);
                float s = saturate(dot(d, g));

                // Cirrus: a projected noise band above the horizon, brighter near the glow.
                float2 uv = d.xz / max(0.08, y + 0.12) * _CirrusScale + _Time.y * _CirrusSpeed;
                half c = SAMPLE_TEXTURE2D(_CloudNoise, sampler_CloudNoise, uv).r;
                half c2 = SAMPLE_TEXTURE2D(_CloudNoise, sampler_CloudNoise, uv * float2(2.3, 0.6) + 0.37).g;
                half cirrus = smoothstep(0.45, 0.85, c * 0.7 + c2 * 0.5);
                cirrus *= smoothstep(0.02, 0.18, y) * (1.0 - smoothstep(0.45, 0.85, y));
                col = lerp(col, _CirrusColor.rgb * (1.0 + pow(s, 6.0) * 0.6), cirrus * _CirrusStrength);

                // Sun: broad warm halo that tints the whole quarter of the sky, plus a hot core.
                col += _GlowColor.rgb * (pow(s, _HaloTightness) * _HaloStrength + pow(s, _GlowTightness) * _GlowStrength);

                return half4(col, 1.0);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
