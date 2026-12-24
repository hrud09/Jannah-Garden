// Stylised running water on a ribbon: the waterfalls off the floating islands, and the rivers that
// feed them. Two lookups of one packed texture (see JikrArea1WaterfallBuilder):
//   R = long streaks, G = foam web, B = break-up noise, A = splash puff (not used here).
//
// UV0: x across 0..1, y FLOW TIME in seconds (rivers: metres, scaled by _FlowScale). Scrolling in
// time rather than distance makes the streaks stretch as the water speeds up, like real water.
// UV1: x fall progress (0 at the brink, 1 at the end), y fade-in, z width in metres.
Shader "Jannah/Environment/Falling Water"
{
    Properties
    {
        [NoScaleOffset] _WaterTex ("Water (streaks, foam, break-up)", 2D) = "gray" {}
        _WaterColor ("Water", Color) = (0.66, 0.89, 1, 1)
        _DeepColor ("Water Shadow", Color) = (0.32, 0.64, 0.92, 1)
        _FoamColor ("Foam", Color) = (1, 1, 1, 1)
        _FlowScale ("Flow Scale (seconds per UV unit)", Float) = 1
        _Tiling ("Tiling (across per metre, per second of flow)", Vector) = (0.16, 0.55, 0, 0)
        _FoamAmount ("Foam", Range(0, 1)) = 0.3
        _FoamAtBrink ("Foam At The Brink", Range(0, 1)) = 0.2
        _FoamAtEdges ("Foam At The Sides", Range(0, 1)) = 0.22
        _FoamWithDrop ("Foam Gained While Falling", Range(0, 1)) = 0.2
        _BreakUp ("Break Into Strands", Range(0, 1)) = 0.6
        _SideRagged ("Ragged Sides", Range(0, 0.4)) = 0.16
        _Opacity ("Opacity", Range(0, 1)) = 0.98
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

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
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_WaterTex);
            SAMPLER(sampler_WaterTex);

            CBUFFER_START(UnityPerMaterial)
                half4 _WaterColor;
                half4 _DeepColor;
                half4 _FoamColor;
                float _FlowScale;
                float4 _Tiling;
                float _FoamAmount;
                float _FoamAtBrink;
                float _FoamAtEdges;
                float _FoamWithDrop;
                float _BreakUp;
                float _SideRagged;
                float _Opacity;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv0 : TEXCOORD0;
                float3 uv1 : TEXCOORD1;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 uv : TEXCOORD0;      // two scrolling lookups
                float4 data : TEXCOORD1;    // across 0..1, progress, fade-in, light
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                float3 p = TransformObjectToWorld(v.positionOS);
                o.positionCS = TransformWorldToHClip(p);

                float width = max(v.uv1.z, 0.01);
                float x = (v.uv0.x - 0.5) * width * _Tiling.x;
                float flow = v.uv0.y * _FlowScale;
                // frac keeps the scroll small: phones lose precision once the game has run for hours.
                o.uv.xy = float2(x, (flow * _Tiling.y) - frac(_Time.y * _Tiling.y));
                o.uv.zw = float2(x * 1.7 + 0.37, (flow * _Tiling.y * 0.8) - frac(_Time.y * _Tiling.y * 0.8));

                float3 N = TransformObjectToWorldNormal(v.normalOS);
                N *= dot(N, GetCameraPositionWS() - p) < 0 ? -1 : 1;
                o.data = float4(v.uv0.x, v.uv1.x, v.uv1.y, 0.8 + 0.2 * saturate(dot(N, _MainLightPosition.xyz) * 0.8 + 0.4));
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half3 a = SAMPLE_TEXTURE2D(_WaterTex, sampler_WaterTex, i.uv.xy).rgb;
                half3 b = SAMPLE_TEXTURE2D(_WaterTex, sampler_WaterTex, i.uv.zw).rgb;
                half across = i.data.x, drop = saturate(i.data.y);

                half streak = a.r * 0.6h + b.r * 0.4h;
                half side = min(across, 1 - across);
                half nearSide = 1 - saturate(side * 4);
                half brink = 1 - saturate(abs(i.data.y - 0.02h) * 9);

                // Foam: a web torn by the streaks, thicker at the brink, the sides and lower down.
                half amount = _FoamAmount + brink * _FoamAtBrink + nearSide * _FoamAtEdges + drop * _FoamWithDrop;
                half web = max(a.g, b.g * 0.85h) * 0.55h + streak * 0.6h;
                half foam = smoothstep(1 - amount, 1.22h - amount, web);

                half3 col = lerp(_DeepColor.rgb, _WaterColor.rgb, saturate(streak * 1.5h - 0.25h));
                // The foam keeps some of the streaks as shade, or a wide sheet turns into flat white.
                half3 white = lerp(_WaterColor.rgb, _FoamColor.rgb, saturate(streak * 1.3h + a.g * 0.35h));
                col = lerp(col, white, foam * 0.92h) * i.data.w;

                // Solid at the top; further down gaps open between the strands and the end is spray.
                half gap = drop * _BreakUp;
                half body = smoothstep(gap - 0.22h, gap + 0.12h, streak * 0.75h + b.b * 0.35h);
                half sides = smoothstep(0, 0.07h, side - (1 - a.b) * _SideRagged * (0.35h + 0.65h * drop));
                half end = 1 - smoothstep(0.7h, 0.97h, drop + (b.b - 0.5h) * 0.12h);
                half alpha = body * sides * end * i.data.z * lerp(_Opacity * 0.95h, _Opacity, foam);
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
