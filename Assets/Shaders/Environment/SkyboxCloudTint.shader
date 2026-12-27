// The garden's painted cubemap sky, with its clouds recoloured. Used by DhikrZoneCloudColors.
//
// Behind its clouds the painted sky is a plain gradient from zenith to nadir, so comparing the cubemap with that
// gradient (_ClearSky) gives how much cloud covers each pixel. Only that cloud is recoloured; the blue is untouched.
// At _Blend 0 it matches Unity's Skybox/Cubemap, unless _Look is on.
//
// _Look is the garden's own sky (JannahLook): the painted clouds are kept, but the sky behind them becomes a
// turquoise-to-gold gradient with a soft glow low on the horizon, and the clouds turn pearl. A zone's sky copies these
// values from the garden's material, so flying up fades from one to the other without a jump.
Shader "Jannah/Environment/Skybox Cloud Tint"
{
    Properties
    {
        _Tint ("Tint Color", Color) = (.5, .5, .5, .5)
        _Exposure ("Exposure", Range(0, 8)) = 1
        _Rotation ("Rotation", Range(0, 360)) = 0
        [NoScaleOffset] _Tex ("Cubemap (HDR)", Cube) = "grey" {}
        [NoScaleOffset] _ClearSky ("Clear Sky Gradient (bottom to top)", 2D) = "black" {}
        _CloudLit ("Cloud Lit Colour", Color) = (1, 1, 1, 1)
        _CloudShadow ("Cloud Shadow Colour", Color) = (0.7, 0.75, 0.9, 1)
        _Blend ("Blend", Range(0, 1)) = 0

        [Header(Garden look)]
        _Look ("Garden Look", Range(0, 1)) = 0
        _LookZenith ("Zenith", Color) = (0.16, 0.46, 0.80, 1)
        _LookSky ("Sky", Color) = (0.50, 0.80, 0.90, 1)
        _LookHorizon ("Horizon", Color) = (1, 0.88, 0.70, 1)
        _LookCloudLit ("Cloud Lit", Color) = (1, 0.98, 0.93, 1)
        _LookCloudShadow ("Cloud Shadow", Color) = (0.90, 0.85, 0.95, 1)
        _LookGlow ("Glow", Color) = (1, 0.80, 0.48, 1)
        _LookGlowDir ("Glow Direction (world)", Vector) = (-0.42, 0.2, 0.9, 0)
        _LookGlowStrength ("Glow Strength", Range(0, 2)) = 0.28
    }

    SubShader
    {
        Tags { "Queue" = "Background" "RenderType" = "Background" "PreviewType" = "Skybox" }
        Cull Off
        ZWrite Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            samplerCUBE _Tex;
            half4 _Tex_HDR;
            sampler2D _ClearSky;
            half4 _Tint;
            half _Exposure;
            float _Rotation;
            half4 _CloudLit;
            half4 _CloudShadow;
            half _Blend;
            half _Look, _LookGlowStrength;
            half4 _LookZenith, _LookSky, _LookHorizon, _LookCloudLit, _LookCloudShadow, _LookGlow;
            float4 _LookGlowDir;

            struct appdata { float4 vertex : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float3 dir : TEXCOORD0;
                float3 world : TEXCOORD1; // unrotated
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float s, c;
                sincos(_Rotation * UNITY_PI / 180.0, s, c);
                float3 p = v.vertex.xyz;
                p.xz = mul(float2x2(c, -s, s, c), p.xz);
                o.vertex = UnityObjectToClipPos(p);
                o.dir = v.vertex.xyz;
                o.world = p;
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                half3 painted = DecodeHDR(texCUBE(_Tex, i.dir), _Tex_HDR);
                half3 grade = _Tint.rgb * unity_ColorSpaceDouble.rgb * _Exposure;

                float up = asin(clamp(normalize(i.dir).y, -1.0, 1.0)) / UNITY_PI + 0.5;
                half3 clear = tex2Dlod(_ClearSky, float4(0.5, up, 0, 0)).rgb;

                // Red separates white cloud from blue sky best. Square roots bring it back to the
                // roughly perceptual space the clouds were painted in.
                half sky = sqrt(clear.r);
                half cloud = saturate((sqrt(painted.r) - sky) / (1.0 - sky));
                cloud = saturate((cloud - 0.03) / 0.97); // ignores texture compression noise

                // Thick, bright cloud takes the lit colour and thin, dim cloud the shadow colour.
                half3 tint = lerp(_CloudShadow.rgb, _CloudLit.rgb, smoothstep(0.25, 0.85, cloud));
                // Denser than painted, or the blue behind muddies the colour; brightened like the sunlit cloud objects.
                half cover = 1.0 - (1.0 - cloud) * (1.0 - cloud);
                half3 recoloured = lerp(clear * grade, tint * 1.2, cover);

                half3 garden = painted * grade;
                if (_Look > 0)
                {
                    float3 d = normalize(i.world);
                    half y = saturate(d.y);
                    half3 look = lerp(_LookHorizon.rgb, _LookSky.rgb, smoothstep(0.0, 0.30, y));
                    look = lerp(look, _LookZenith.rgb, smoothstep(0.18, 0.95, y));
                    half s = saturate(dot(d, normalize(_LookGlowDir.xyz)));
                    half s2 = s * s, s8 = s2 * s2 * s2 * s2;
                    half glow = s8 * 0.45 + s8 * s8 * s8 * 0.55;
                    half3 cloudTint = lerp(_LookCloudShadow.rgb, _LookCloudLit.rgb, smoothstep(0.15, 0.75, cloud));
                    cloudTint = lerp(cloudTint, _LookHorizon.rgb, (1.0 - smoothstep(0.02, 0.35, y)) * 0.55);
                    look = lerp(look, cloudTint, cover * 0.92);
                    look += _LookGlow.rgb * (glow * _LookGlowStrength);
                    garden = lerp(garden, look, _Look);
                }
                return half4(lerp(garden, lerp(painted * grade, recoloured, step(0.0001, cloud)), _Blend), 1);
            }
            ENDCG
        }
    }

    Fallback Off
}
