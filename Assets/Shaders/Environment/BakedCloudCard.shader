// A cumulus cloud on one camera-facing card. The cloud itself was ray marched in the editor
// (CloudBake.compute) and stored as LIGHTING, not colour, so it still follows the scene's sun:
//   R = light when the sun is to the right, G = to the left, B = sky light from above, A = opacity.
// One texture lookup per pixel. Cards are cut to the cloud's outline, so little is wasted on air.
//
// With no depth texture on the mobile pipeline there are no soft particles; instead each card is
// told where the cloud sea and the nearest island's rock are, and fades out as it reaches them.
Shader "Jannah/Environment/Baked Cloud Card"
{
    Properties
    {
        [NoScaleOffset] _Atlas ("Baked Clouds", 2D) = "white" {}
        _LitColor ("Sunlit", Color) = (1, 0.985, 0.95, 1)
        _ShadeColor ("Shade", Color) = (0.6, 0.72, 0.92, 1)
        _HorizonColor ("Horizon", Color) = (0.86, 0.93, 1, 1)
        _Contrast ("Light Contrast", Range(0.5, 3)) = 1.4
        _SilverLining ("Silver Lining", Range(0, 2)) = 0.5
        _Tilt ("Lean Toward Camera", Range(0, 1)) = 0.6
        _NearFade ("Near Fade (gone at x, full at y)", Vector) = (8, 26, 0, 0)
        _Sway ("Sway (sideways m, up m, speed)", Vector) = (2.5, 0.7, 0.09, 0)
        _Churn ("Churn (amount, speed)", Vector) = (0.0035, 0.35, 0, 0)
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" "DisableBatching" = "True" }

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

            TEXTURE2D(_Atlas);
            SAMPLER(sampler_Atlas);

            CBUFFER_START(UnityPerMaterial)
                half4 _LitColor;
                half4 _ShadeColor;
                half4 _HorizonColor;
                float _Contrast;
                float _SilverLining;
                float _Tilt;
                float4 _NearFade;
                float4 _Sway;
                float4 _Churn;
            CBUFFER_END

            struct Attributes
            {
                float3 centreOS : POSITION;     // shared by every vertex of a card
                float2 uv : TEXCOORD0;
                float4 corner : TEXCOORD1;      // xy offset in metres, z phase 0..1, w sway scale
                float4 island : TEXCOORD2;      // x, z, radius, bottom y (radius 0 = none), from the object's origin
                float4 fades : TEXCOORD3;       // island top y, sea y (from the object's origin), sea fade distance
                half4 color : COLOR;            // r brightness, g mirrored, b haze, a opacity
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 uv : TEXCOORD0;          // xy atlas, zw churn angles
                float3 positionWS : TEXCOORD1;
                half4 light : TEXCOORD2;        // x right/left blend, y toward-sun, z brightness, w haze
                float4 island : TEXCOORD3;
                float4 fades : TEXCOORD4;       // 1/height of island, island bottom, sea y, 1/sea fade
                half opacity : TEXCOORD5;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                float phase = v.corner.z * 6.2832;
                float t = _Time.y * _Sway.z;
                float3 centre = TransformObjectToWorld(v.centreOS);
                centre.xz += float2(cos(phase * 2.3), sin(phase * 2.3)) * sin(t + phase) * _Sway.x * v.corner.w;
                centre.y += sin(t * 1.7 + phase) * _Sway.y * v.corner.w;

                float3 toCam = GetCameraPositionWS() - centre;
                float dist = length(toCam);
                float3 V = toCam / max(dist, 1e-3);
                float3 right = normalize(cross(V, float3(0, 1, 0)) + float3(1e-5, 0, 0));
                float3 camUp = cross(right, V);
                float3 up = normalize(lerp(float3(0, 1, 0), camUp, _Tilt));
                float3 p = centre + right * v.corner.x + up * v.corner.y;

                o.positionWS = p;
                o.positionCS = TransformWorldToHClip(p);
                o.uv = float4(v.uv, v.uv.yx * 40 + _Time.y * _Churn.y + phase);

                float3 L = _MainLightPosition.xyz;
                half side = dot(L, right) * (1 - 2 * v.color.g);
                o.light.x = smoothstep(-0.6, 0.6, side);
                half toSun = saturate(dot(-V, L));
                o.light.y = toSun * toSun * toSun * _SilverLining;
                o.light.z = v.color.r;
                o.light.w = v.color.b;
                o.opacity = v.color.a * saturate((dist - _NearFade.x) / max(0.01, _NearFade.y - _NearFade.x));

                // Heights and places are stored from the object's origin, so the clouds can be moved.
                float3 origin = TransformObjectToWorld(float3(0, 0, 0));
                o.island = v.island + float4(origin.xz, 0, origin.y);
                o.fades = float4(1 / max(1, v.fades.x - v.island.w), o.island.w, v.fades.y + origin.y, 1 / max(0.01, v.fades.z));
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half4 c = SAMPLE_TEXTURE2D(_Atlas, sampler_Atlas, i.uv.xy + sin(i.uv.zw) * _Churn.x);
                half alpha = c.a * i.opacity;

                // Melt into the sea below...
                alpha *= smoothstep(0, 1, (i.positionWS.y - i.fades.z) * i.fades.w);
                // ...and off the island's rock, a cone-ish mass under a round top.
                float k = saturate((i.positionWS.y - i.fades.y) * i.fades.x);
                float rock = i.island.z * sqrt(sqrt(k));
                float2 off = i.positionWS.xz - i.island.xy;
                alpha *= saturate(1 - (rock + 7 - sqrt(dot(off, off))) * 0.15 * step(0.01, i.island.z));

                half sun = lerp(c.g, c.r, i.light.x);
                half lit = saturate(pow(sun, _Contrast) * 0.75h + c.b * 0.35h);
                half3 col = lerp(_ShadeColor.rgb, _LitColor.rgb, lit) * i.light.z;
                col += _LitColor.rgb * i.light.y * (1 - c.a);
                col = lerp(col, _HorizonColor.rgb, i.light.w);
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
