// Blossom petals drifting through the air around the camera. One static mesh, one draw: every petal lives in a box
// that wraps round the camera, so a few hundred petals fill the whole garden. The petals are small opaque diamonds,
// so there is no transparency to overdraw. Motion is all in the vertex shader.
// Vertex data (JannahLookBuilder): position = home in the box (0..1), uv = corner (-1..1), uv2 = random, petal index 0..1.
Shader "Jannah/Environment/Drifting Petals"
{
    Properties
    {
        _ColorA ("Blossom", Color) = (1, 0.70, 0.80, 1)
        _ColorB ("Pearl", Color) = (1, 0.93, 0.84, 1)
        _Box ("Box Size (m)", Vector) = (34, 12, 34, 0)
        _Drift ("Drift (m/s)", Vector) = (0.7, -0.45, 0.35, 0)
        _Size ("Petal Size (m)", Float) = 0.055
        _Amount ("Amount", Range(0, 1)) = 1
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry+30" "IgnoreProjector" = "True" }
        Cull Off
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                half4 _ColorA, _ColorB;
                float4 _Box, _Drift;
                float _Size, _Amount;
            CBUFFER_END
            float _UnderwaterWeight; // global, from UnderwaterEffect: no petals under water
            struct Attributes { float3 home : POSITION; float2 corner : TEXCOORD0; float2 rnd : TEXCOORD1; };
            struct Varyings { float4 positionCS : SV_POSITION; half3 color : COLOR; };

            Varyings vert(Attributes i)
            {
                Varyings o = (Varyings)0;
                float t = _Time.y, r = i.rnd.x;
                float3 p = i.home * _Box.xyz + _Drift.xyz * (t * (0.7 + 0.6 * r));
                p.x += sin(t * 0.9 + r * 40.0) * 0.5;
                p.z += cos(t * 0.7 + r * 57.0) * 0.5;
                float3 cam = _WorldSpaceCameraPos;
                float3 q = (frac((p - cam) / _Box.xyz + 0.5) - 0.5) * _Box.xyz;
                // Shrink away at the walls of the box, right in front of the lens, and past the wanted amount.
                float2 edge = abs(q.xz) / _Box.xz * 2.0;
                float size = _Size * (0.7 + 0.7 * r) * saturate((1.0 - max(edge.x, edge.y)) * 5.0) * saturate((length(q) - 2.5) * 0.5);
                size *= step(i.rnd.y, _Amount) * (1.0 - saturate(_UnderwaterWeight * 4.0));
                float a = t * (1.0 + r * 1.6) + r * 30.0, b = t * 0.8 + r * 71.0;
                float sa, ca, sb, cb;
                sincos(a, sa, ca); sincos(b, sb, cb);
                float3 right = float3(ca, sa * sb, sa * cb), up = float3(-sa * 0.4, cb, ca * 0.6 - sb * 0.3);
                float3 w = cam + q + (right * i.corner.x + up * i.corner.y * 1.5) * size;
                o.positionCS = TransformWorldToHClip(w);
                if (unity_OrthoParams.w > 0.5) o.positionCS = float4(2, 2, 2, 1); // not on the minimap
                o.color = lerp(_ColorA.rgb, _ColorB.rgb, frac(r * 7.31)) * (0.88 + 0.22 * sa);
                return o;
            }
            half4 frag(Varyings i) : SV_Target { return half4(i.color, 1); }
            ENDHLSL
        }
    }
    Fallback Off
}
