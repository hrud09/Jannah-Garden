// Foam where a waterfall lands in a lake. Two looks from one shader:
//  * the pool (default): a flat skirt round the line where the water lands. White churn at the
//    contact, then rings of foam that travel outward and tear apart.
//  * the splash (FOAM_SPLASH): a handful of puffs thrown up from the same line. They are animated
//    entirely in the vertex shader - no particle system, no CPU cost, one draw.
//
// Pool:   UV0 = metres round the skirt, metres out from the contact line.
// Splash: position = where the puff is born, UV0 = corner -1..1, UV1 = phase, size, height, drift;
//         normal = the direction it is thrown.
Shader "Jannah/Environment/Waterfall Foam"
{
    Properties
    {
        [NoScaleOffset] _WaterTex ("Water (streaks, foam, break-up, puff)", 2D) = "gray" {}
        _FoamColor ("Foam", Color) = (1, 1, 1, 1)
        _ShadeColor ("Foam Shade", Color) = (0.7, 0.88, 0.98, 1)
        _Radius ("Reach (metres)", Float) = 6.5
        _Core ("Solid Churn (metres)", Float) = 1.3
        _Speed ("Spread Speed (metres per second)", Float) = 0.8
        _Tiling ("Tiles Per Metre", Float) = 0.2
        _Opacity ("Opacity", Range(0, 1)) = 0.95
        _Rate ("Splash Rate (per second)", Float) = 0.75
        [Toggle(FOAM_SPLASH)] _Splash ("Splash Puffs", Float) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+5" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" "DisableBatching" = "True" }

        Pass
        {
            Name "ForwardUnlit"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma shader_feature_local _ FOAM_SPLASH
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_WaterTex);
            SAMPLER(sampler_WaterTex);

            CBUFFER_START(UnityPerMaterial)
                half4 _FoamColor;
                half4 _ShadeColor;
                float _Radius;
                float _Core;
                float _Speed;
                float _Tiling;
                float _Opacity;
                float _Rate;
                float _Splash;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv0 : TEXCOORD0;
                float4 uv1 : TEXCOORD1;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 uv : TEXCOORD0;
                float3 data : TEXCOORD1;    // pool: metres out, ring phase; splash: opacity, height in puff
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                float3 p = TransformObjectToWorld(v.positionOS);
            #ifdef FOAM_SPLASH
                float age = frac(_Time.y * _Rate + v.uv1.x);
                float3 thrown = TransformObjectToWorldNormal(v.normalOS);
                p += thrown * (v.uv1.w * age);
                p.y += v.uv1.z * 4 * age * (1 - age * 0.75);
                float size = v.uv1.y * (0.45 + 0.75 * age);
                float turn = v.uv1.x * 6.2832 + age * 0.6;
                float2 c = v.uv0;
                // The card stays upright-ish by facing the camera; only the picture on it turns.
                p += UNITY_MATRIX_V[0].xyz * (c.x * size) + UNITY_MATRIX_V[1].xyz * (c.y * size);
                float2 r = float2(c.x * cos(turn) - c.y * sin(turn), c.x * sin(turn) + c.y * cos(turn));
                o.uv = float4(r * 0.35 + 0.5, 0, 0);
                o.data = float3(saturate(age * 6) * saturate((1 - age) * 1.5), c.y, 0);
            #else
                float scroll = frac(_Time.y * _Speed * _Tiling);
                float scroll2 = frac(_Time.y * _Speed * _Tiling * 0.62);
                o.uv.xy = float2(v.uv0.x * _Tiling, v.uv0.y * _Tiling - scroll);
                o.uv.zw = float2(v.uv0.x * _Tiling * 0.7 + 0.4, v.uv0.y * _Tiling * 0.7 - scroll2);
                o.data = float3(v.uv0.y, v.uv0.y * 3.3 - frac(_Time.y * _Speed * 0.5252) * 6.28318, 0);
            #endif
                o.positionCS = TransformWorldToHClip(p);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
            #ifdef FOAM_SPLASH
                half4 t = SAMPLE_TEXTURE2D(_WaterTex, sampler_WaterTex, i.uv.xy);
                half3 c = lerp(_ShadeColor.rgb, _FoamColor.rgb, saturate(0.65h + i.data.y * 0.5h));
                return half4(c, t.a * i.data.x * _Opacity);
            #else
                half3 a = SAMPLE_TEXTURE2D(_WaterTex, sampler_WaterTex, i.uv.xy).rgb;
                // Bent by the first lookup, so the web curls instead of showing straight cell walls.
                half3 b = SAMPLE_TEXTURE2D(_WaterTex, sampler_WaterTex, i.uv.zw + (a.b - 0.5h) * 0.16h).rgb;
                half away = i.data.x + (b.b - 0.5h) * 1.1h;
                half reach = saturate(1 - away / _Radius);
                half ring = 0.5h + 0.5h * sin(i.data.y + b.b * 5);
                half amount = reach * (0.66h + 0.34h * ring);
                half web = max(a.g * 0.7h, b.g) * 0.55h + a.b * 0.3h + b.b * 0.25h;
                half foam = smoothstep(1 - amount, 1.2h - amount, web);
                half core = 1 - smoothstep(_Core * 0.45h, _Core * 1.7h, away);
                foam = max(foam, core * (0.75h + 0.35h * a.b));
                half3 c = lerp(_ShadeColor.rgb, _FoamColor.rgb, saturate(web * 0.9h + core * 0.4h + 0.2h));
                return half4(c, saturate(foam) * saturate(reach * 4) * _Opacity);
            #endif
            }
            ENDHLSL
        }
    }

    Fallback Off
}
