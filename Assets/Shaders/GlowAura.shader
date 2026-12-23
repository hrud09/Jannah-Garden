// The light round glowing trees: haze round the canopy, drifting sparks (both camera-facing cards) and pools of light on
// the grass. All cards of a scene are one mesh. Blended as "tint + light", so it also shows against white clouds.
// Vertex data: position = centre, colour = light (alpha = strength), uv = corner (-1..1),
// uv2 = radius (0 = a ground pool: position used as is), sideways drift, phase, metres pulled toward the camera.
Shader "Jannah/Environment/Glow Aura"
{
    Properties
    {
        _Strength("Strength", Range(0, 3)) = 1
        _Cover("Tint Over Background", Range(0, 1)) = 0.6
        _Falloff("Falloff", Range(0.5, 6)) = 2
        _Pulse("Breathing", Range(0, 1)) = 0.12
        _PulseSpeed("Breathing Speed", Float) = 0.9
        _Rise("Sparks Rise (m)", Float) = 0
        _NearFade("Fade Near The Camera (x radius)", Float) = 1
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent+20" "IgnoreProjector" = "True" }
        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Blend One OneMinusSrcAlpha
            ZWrite Off
            Cull Off
            Offset -1, -1
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                half _Strength, _Cover, _Falloff, _Pulse;
                float _PulseSpeed, _Rise, _NearFade;
            CBUFFER_END
            struct Attributes { float4 p : POSITION; half4 color : COLOR; float2 uv : TEXCOORD0; float4 d : TEXCOORD1; };
            struct Varyings { float4 positionCS : SV_POSITION; half4 color : COLOR; half2 uv : TEXCOORD0; };

            Varyings Vert(Attributes i)
            {
                Varyings o;
                float3 c = TransformObjectToWorld(i.p.xyz);
                half fade = 1.0 + _Pulse * sin(_Time.y * _PulseSpeed + i.d.z);
                if (_Rise > 0)
                {
                    float life = frac(_Time.y * (0.06 + 0.04 * frac(i.d.z * 3.7)) + i.d.z);
                    c.y += life * _Rise;
                    c.xz += i.d.y * float2(sin(_Time.y * 0.7 + i.d.z * 9.0), cos(_Time.y * 0.6 + i.d.z * 7.0));
                    fade *= saturate(life * 5.0) * saturate((1.0 - life) * 3.0) * (0.65 + 0.35 * sin(_Time.y * 3.0 + i.d.z * 20.0));
                }
                float3 toCam = _WorldSpaceCameraPos - c;
                float dist = length(toCam);
                float3 w = c + (UNITY_MATRIX_V[0].xyz * i.uv.x + UNITY_MATRIX_V[1].xyz * i.uv.y) * i.d.x;
                o.positionCS = TransformWorldToHClip(w);
                if (i.d.x > 0)
                {
                    // Test depth as if the card stood nearer the camera: it never cuts through branches or ground.
                    float pull = min(i.d.w, dist * 0.6);
                    float4 nearer = TransformWorldToHClip(w + normalize(_WorldSpaceCameraPos - w) * pull);
                    o.positionCS.z = nearer.z / nearer.w * o.positionCS.w;
                    fade *= saturate((dist / i.d.x - _NearFade) * 0.8);
                }
                half fog = ComputeFogFactor(o.positionCS.z);
                #if defined(FOG_LINEAR) || defined(FOG_EXP) || defined(FOG_EXP2)
                    fade *= saturate(ComputeFogIntensity(fog));
                #endif
                o.color = half4(i.color.rgb, i.color.a * fade);
                o.uv = i.uv;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                half r = saturate(2.0 - 2.0 * length(i.uv)); // even inside, fading over the outer half: a halo, not a white-out
                half a = saturate(pow(r, _Falloff) * i.color.a * _Strength);
                return half4(i.color.rgb * a, a * _Cover);
            }
            ENDHLSL
        }
    }
    FallBack Off
}