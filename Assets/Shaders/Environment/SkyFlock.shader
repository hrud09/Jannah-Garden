// White birds gliding in slow circles, wings beating now and then. One static mesh, one draw, no animators: flight
// path, banking and wing beat are all in the vertex shader.
// Vertex data (JannahLookBuilder): position = bird-space point (x across, z forward), uv = wing (0 body, 1 tip), bird random,
// uv2 = flock index, place in flock.
Shader "Jannah/Environment/Sky Flock"
{
    Properties
    {
        _Lit ("Sunlit", Color) = (1, 0.98, 0.93, 1)
        _Shade ("Shade", Color) = (0.74, 0.76, 0.86, 1)
        _Center ("Circle Centre (world)", Vector) = (100, 34, 150, 0)
        _Radius ("Circle Radius (m)", Float) = 42
        _Speed ("Speed (m/s)", Float) = 6
        _Scale ("Bird Size", Float) = 1
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry+45" "IgnoreProjector" = "True" }
        Cull Off
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                half4 _Lit, _Shade;
                float4 _Center;
                float _Radius, _Speed, _Scale;
            CBUFFER_END
            struct Attributes { float3 p : POSITION; float2 wing : TEXCOORD0; float2 flock : TEXCOORD1; };
            struct Varyings { float4 positionCS : SV_POSITION; half3 color : COLOR; };

            Varyings vert(Attributes i)
            {
                Varyings o = (Varyings)0;
                float f = i.flock.x, place = i.flock.y, r = i.wing.y, t = _Time.y;
                float radius = _Radius * (0.75 + 0.35 * f) + sin(t * 0.13 + f * 5.0) * 6.0;
                float dir = fmod(f, 2.0) < 0.5 ? 1.0 : -1.0;
                float ang = dir * (t * _Speed / radius - place * 0.055) + f * 2.4;
                float s, c;
                sincos(ang, s, c);
                float side = (frac(place * 0.5) < 0.25 ? 1.0 : -1.0) * place * 0.9;  // loose V
                float3 centre = _Center.xyz + float3(c, 0, s) * (radius + side);
                centre.y += f * 7.0 + sin(t * 0.35 + r * 9.0) * 1.4 + r * 2.5;
                float3 fwd = float3(-s, 0, c) * dir;
                float3 outward = float3(c, 0, s);
                float3 up = normalize(float3(0, 1, 0) - outward * 0.28);                 // banks into the turn
                float3 right = cross(up, fwd);
                // A few beats, then a glide.
                float beat = saturate(sin(t * 0.5 + r * 20.0) * 2.0);
                float flap = sin(t * (8.0 + r * 2.0) + r * 31.0) * lerp(0.08, 0.75, beat) + 0.18;
                float3 q = i.p * _Scale;
                q.y += abs(i.p.x) * _Scale * flap;
                float3 w = centre + right * q.x + up * q.y + fwd * q.z;
                o.positionCS = TransformWorldToHClip(w);
                if (unity_OrthoParams.w > 0.5) o.positionCS = float4(2, 2, 2, 1);
                o.color = lerp(_Shade.rgb, _Lit.rgb, saturate(0.55 + flap * i.wing.x * 0.6 + 0.2 * (1.0 - i.wing.x)));
                return o;
            }
            half4 frag(Varyings i) : SV_Target { return half4(i.color, 1); }
            ENDHLSL
        }
    }
    Fallback Off
}
