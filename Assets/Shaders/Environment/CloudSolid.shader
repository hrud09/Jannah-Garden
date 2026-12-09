// Solid, painterly cumulus for the Cloud Garden: the walkable cloud islands, the cloud bridges and
// the cloud sea below them.
//
// Why opaque meshes instead of billboards: a billboard cloud is all overdraw - every puff is a
// transparent card blended over the ones behind it, and a sea of them fills the screen several
// times over. These clouds are merged meshes of overlapping puffs (CloudGardenBuilder sculpts
// them and deletes every triangle buried inside a neighbour), drawn opaque, front to back, with
// early-Z. One draw call per island, zero overdraw, and they can be stood on and cast shadows.
//
// What makes them read as soft cloud rather than plastic blobs is all in the shading:
//  * Wrapped, pastel two-tone lighting (cream in the sun, lavender in shade) instead of Lambert.
//  * Baked crevice occlusion in vertex colour R, so the seams between puffs shade like billows.
//  * One world-space noise lookup that ripples the light terminator into cauliflower lobes.
//  * A warm rim glow, stronger looking toward the sun (silver lining).
//  * Silhouette haze: grazing angles blend toward the fog colour, which hides the polygonal
//    outline of each puff and is what makes the edge look soft.
//  * Mass normal: each puff's lighting normal is bent toward the whole cloud's rounded mass, so
//    light rolls across an island instead of shading every puff as its own snowball.
//  * Scattering: a glow toward the sun and on thin shaded edges (vapour is translucent; snow
//    only reflects).
//  * Fringe (CLOUD_FRINGE, a second transparent material on the same mesh): a shell pushed out
//    along the normal, faded by view angle and eroded by drifting noise into soft vapour edges.
//
// Vertex colour: R = crevice occlusion (1 = open), G = per-puff random, B = breathing weight.
Shader "Jannah/Environment/Cloud Solid"
{
    Properties
    {
        [NoScaleOffset] _CloudNoise ("Billow Noise (R)", 2D) = "gray" {}
        _NoiseScale ("Billow Noise Scale (per metre)", Float) = 0.05
        _NoiseStrength ("Billow Shading Strength", Range(0, 1)) = 0.35

        [Header(Colour)]
        _LitColor ("Sunlit", Color) = (1, 0.96, 0.88, 1)
        _ShadowColor ("Shade", Color) = (0.84, 0.83, 0.94, 1)
        _CreviceColor ("Crevice", Color) = (0.64, 0.65, 0.84, 1)
        _Wrap ("Light Wrap", Range(0, 1)) = 0.5
        _Softness ("Terminator Softness", Range(0.05, 1)) = 0.7
        _AmbientStrength ("Sky Ambient", Range(0, 1)) = 0.25
        _AOStrength ("Crevice Strength", Range(0, 1)) = 0.85
        _AOContrast ("Crevice Contrast", Range(0.5, 3)) = 1
        // Painters warm the band where a billow turns from light to shade; without it the
        // transition reads as plain grey-blue plastic.
        _TerminatorColor ("Terminator Warmth Colour", Color) = (1, 0.82, 0.72, 1)
        _TerminatorWarmth ("Terminator Warmth", Range(0, 1)) = 0
        _ShadowStrength ("Received Shadow Strength", Range(0, 1)) = 0.55
        _Variation ("Per-puff Brightness Variation", Range(0, 0.2)) = 0.05

        [Header(Rim)]
        _RimColor ("Rim Glow", Color) = (1, 0.92, 0.76, 1)
        _RimPower ("Rim Power", Range(0.5, 8)) = 3
        _RimStrength ("Rim Strength", Range(0, 2)) = 0.45
        _SilverLining ("Toward-Sun Silver Lining", Range(0, 3)) = 1.0
        _EdgeHaze ("Silhouette Haze", Range(0, 1)) = 0.35
        // Constant veil of the fog colour, for aerial perspective on clouds that lie far below
        // or behind the subject (the cloud sea) independent of the scene's fog distances.
        _Haze ("Distance Haze", Range(0, 1)) = 0

        [Header(Volume)]
        // Bends each puff's lighting normal toward the whole cloud's rounded mass (an ellipsoid
        // around the object pivot). Without it every puff shades as its own snowball, with a hard
        // terminator; with it light rolls softly across the whole cloud like real cumulus.
        _ShapeBlend ("Mass Normal Blend", Range(0, 1)) = 0
        _ShapeOffsetY ("Mass Centre Height (m from pivot)", Float) = -4
        _ShapeSquash ("Mass Vertical Squash", Range(0.3, 3)) = 1.3
        // Light scattering through the cloud: a glow looking toward the sun and on thin edges.
        _ScatterColor ("Scatter Colour", Color) = (1, 0.9, 0.82, 1)
        _ScatterStrength ("Forward Scatter", Range(0, 2)) = 0
        _ScatterPower ("Forward Scatter Tightness", Range(1, 16)) = 4
        _EdgeGlow ("Shade-side Edge Glow", Range(0, 2)) = 0

        [Header(Fringe)]
        // Used only by the CLOUD_FRINGE material: a transparent shell pushed out along the normal
        // whose silhouette is eroded by drifting noise, so the hard mesh edge turns to soft vapour.
        _FringeWidth ("Fringe Width (m)", Float) = 0.6
        _FringeInner ("Fringe Inner Edge (N.V)", Range(0.05, 1)) = 0.55
        _FringeSoft ("Fringe Outer Softness (N.V)", Range(0.01, 1)) = 0.3
        _FringeErode ("Fringe Erosion", Range(0, 0.95)) = 0.35
        _FringeOpacity ("Fringe Opacity", Range(0, 1)) = 0.9
        _FringeNoiseScale ("Fringe Noise Scale (per metre)", Float) = 0.35
        [HideInInspector] _SrcBlend ("Src Blend", Float) = 1
        [HideInInspector] _DstBlend ("Dst Blend", Float) = 0
        [HideInInspector] _ZWrite ("ZWrite", Float) = 1

        [Header(Motion and Fog)]
        // x: amplitude (m), y: speed, z: spatial frequency (per metre)
        _Breathe ("Breathing (amp, speed, frequency)", Vector) = (0.12, 0.35, 0.08, 0)
        _FogInfluence ("Fog Influence", Range(0, 1)) = 1
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
            "RenderPipeline" = "UniversalPipeline"
        }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        TEXTURE2D(_CloudNoise);
        SAMPLER(sampler_CloudNoise);

        // Identical in every pass so the SRP batcher keeps all clouds in one batch.
        CBUFFER_START(UnityPerMaterial)
            float  _NoiseScale;
            float  _NoiseStrength;
            half4  _LitColor;
            half4  _ShadowColor;
            half4  _CreviceColor;
            float  _Wrap;
            float  _Softness;
            float  _AmbientStrength;
            float  _AOStrength;
            float  _AOContrast;
            half4  _TerminatorColor;
            float  _TerminatorWarmth;
            float  _ShadowStrength;
            float  _Variation;
            half4  _RimColor;
            float  _RimPower;
            float  _RimStrength;
            float  _SilverLining;
            float  _EdgeHaze;
            float  _Haze;
            float  _ShapeBlend;
            float  _ShapeOffsetY;
            float  _ShapeSquash;
            half4  _ScatterColor;
            float  _ScatterStrength;
            float  _ScatterPower;
            float  _EdgeGlow;
            float  _FringeWidth;
            float  _FringeInner;
            float  _FringeSoft;
            float  _FringeErode;
            float  _FringeOpacity;
            float  _FringeNoiseScale;
            float  _SrcBlend;
            float  _DstBlend;
            float  _ZWrite;
            float4 _Breathe;
            float  _FogInfluence;
        CBUFFER_END

        // Slow swell along the normal. Weighted by vertex colour B so the island tops, where
        // plants and trees stand, stay still while the billowed sides and undersides breathe.
        float3 BreatheWS(float3 positionWS, float3 normalWS, float weight)
        {
            float w = _Breathe.z;
            float wave = sin(_Time.y * _Breathe.y + dot(positionWS, float3(w, w * 0.7, w * 1.3)))
                       + 0.5 * sin(_Time.y * _Breathe.y * 1.7 + dot(positionWS, float3(-w * 1.9, w, w * 0.6)));
            return positionWS + normalWS * (wave * 0.66 * _Breathe.x * weight);
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            Cull Back
            ZWrite [_ZWrite]
            Blend [_SrcBlend] [_DstBlend]

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            // Low tier: drop the billow noise lookup (the only texture fetch).
            #pragma shader_feature_local_fragment _ CLOUD_SOLID_CHEAP
            // The soft vapour shell drawn over an island (a second, transparent material).
            #pragma shader_feature_local _ CLOUD_FRINGE

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                half4  color      : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                half4  color      : TEXCOORD2;
                float  fogFactor  : TEXCOORD3;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes input)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
                float3 positionWS = BreatheWS(TransformObjectToWorld(input.positionOS.xyz), normalWS, input.color.b);

            #ifdef CLOUD_FRINGE
                // Push the shell out a varying distance, so the vapour edge is uneven.
                float2 fuv = float2(positionWS.x + positionWS.z * 0.6, positionWS.y + positionWS.z * 0.4) * (_FringeNoiseScale * 0.35);
                half fn = SAMPLE_TEXTURE2D_LOD(_CloudNoise, sampler_CloudNoise, fuv, 0).r;
                positionWS += normalWS * (_FringeWidth * (0.55 + 0.9 * fn));
            #endif

                o.positionWS = positionWS;
                o.normalWS = normalWS;
                o.positionCS = TransformWorldToHClip(positionWS);
                o.color = input.color;
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float3 N = normalize(input.normalWS);
                float3 V = normalize(GetWorldSpaceViewDir(input.positionWS));

                float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                Light light = GetMainLight(shadowCoord);

                // Lighting normal: the puff's own normal bent toward the cloud's overall mass, so
                // light rolls across the whole island instead of shading every puff separately.
                float3 mass = (input.positionWS - (GetObjectToWorldMatrix()._m03_m13_m23 + float3(0.0, _ShapeOffsetY, 0.0)))
                            * float3(1.0, _ShapeSquash, 1.0);
                float3 NL = normalize(lerp(N, normalize(mass + float3(0.0, 1e-3, 0.0)), _ShapeBlend));
                float ndl = dot(NL, light.direction);

            #ifndef CLOUD_SOLID_CHEAP
                // Cheap two-plane projection (top and front), blended by the normal: enough to
                // ripple the terminator into lobes without a full triplanar's three fetches.
                float2 uvTop = input.positionWS.xz * _NoiseScale;
                float2 uvSide = float2(input.positionWS.x + input.positionWS.z, input.positionWS.y) * (_NoiseScale * 1.3);
                float topW = saturate(abs(N.y) * 1.4 - 0.2);
                half n = lerp(SAMPLE_TEXTURE2D(_CloudNoise, sampler_CloudNoise, uvSide).r,
                              SAMPLE_TEXTURE2D(_CloudNoise, sampler_CloudNoise, uvTop).r, topW);
                ndl += (n - 0.5) * 2.0 * _NoiseStrength;
            #endif

                // Wrapped diffuse with a wide, soft terminator: the painted look of the reference.
                float t = saturate((ndl + _Wrap) / (1.0 + _Wrap));
                t = smoothstep(0.5 - _Softness * 0.5, 0.5 + _Softness * 0.5, t);
                t *= lerp(1.0, light.shadowAttenuation, _ShadowStrength);

                half ao = lerp(1.0h, pow(max(input.color.r, 0.001h), _AOContrast), _AOStrength);

                half3 lit = _LitColor.rgb * light.color;
                half3 col = lerp(_ShadowColor.rgb, lit, t);
                col += _TerminatorColor.rgb * (4.0 * t * (1.0 - t) * _TerminatorWarmth);
                col = lerp(_CreviceColor.rgb, col, ao);
                col += SampleSH(NL) * (_AmbientStrength * ao);
                col *= 1.0h + (input.color.g - 0.5h) * 2.0h * _Variation;

                // Rim: a warm glow on the sunlit silhouettes (and all of them looking toward the
                // sun). Kept off the shaded side so the billows there stay crisp and cool.
                float ndv = saturate(dot(N, V));
                float fres = pow(1.0 - ndv, _RimPower);
                float toSun = saturate(dot(-V, light.direction));
                float towardSun = pow(toSun, 6.0);
                float litSide = saturate(dot(N, light.direction) * 0.8 + 0.4);
                col += _RimColor.rgb * light.color * fres * (_RimStrength * litSide + _SilverLining * towardSun) * ao;

                // Scattering: vapour is translucent. Looking toward the sun the whole cloud glows
                // (most at its thin edges), and the shaded side's edges catch light through it.
                // This is what separates a cloud from packed snow, which only reflects.
                float thin = 1.0 - ndv;
                col += _ScatterColor.rgb * light.color * (pow(toSun, _ScatterPower) * (0.3 + 0.7 * thin) * _ScatterStrength);
                col += _ScatterColor.rgb * light.color * (saturate(0.35 - ndl) * fres * _EdgeGlow);

                // Silhouette haze: soft edges for a hard-edged mesh.
                col = lerp(col, unity_FogColor.rgb, saturate(fres * _EdgeHaze + _Haze));

                col = lerp(col, MixFog(col, input.fogFactor), _FogInfluence);

                half alpha = 1.0h;
            #ifdef CLOUD_FRINGE
                // Shell opacity by view angle: zero at the shell's own silhouette (the outermost
                // vapour), rising where it overlaps the solid edge, and gone again over the face of
                // the cloud where the solid shows through. Drifting noise erodes it into wisps.
                float band = smoothstep(0.0, _FringeSoft, ndv) * (1.0 - smoothstep(_FringeInner, _FringeInner + 0.25, ndv));
                // Not on the tops: they carry the lawn and plants, which a veil would wash out.
                band *= saturate((0.45 - N.y) * 3.0);
                float drift = _Time.y * 0.015;
                float2 wuvA = float2(input.positionWS.x + input.positionWS.z * 0.7, input.positionWS.y) * _FringeNoiseScale + drift;
                float2 wuvB = input.positionWS.xz * (_FringeNoiseScale * 0.8) - drift;
                half wisp = lerp(SAMPLE_TEXTURE2D(_CloudNoise, sampler_CloudNoise, wuvA).r,
                                 SAMPLE_TEXTURE2D(_CloudNoise, sampler_CloudNoise, wuvB).r, saturate(abs(N.y) * 1.4 - 0.2));
                alpha = band * saturate((wisp - _FringeErode * (1.0 - band * 0.5)) / max(1e-3, 1.0 - _FringeErode)) * _FringeOpacity;
                clip(alpha - 0.004);
            #endif
                return half4(col, alpha);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                half4  color      : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            float4 vert(Attributes input) : SV_POSITION
            {
                UNITY_SETUP_INSTANCE_ID(input);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
                float3 positionWS = BreatheWS(TransformObjectToWorld(input.positionOS.xyz), normalWS, input.color.b);

            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 lightDirectionWS = normalize(_LightPosition - positionWS);
            #else
                float3 lightDirectionWS = _LightDirection;
            #endif

                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS));
                return ApplyShadowClamping(positionCS);
            }

            half4 frag() : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            ZWrite On
            ColorMask R
            Cull Back

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                half4  color      : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            float4 vert(Attributes input) : SV_POSITION
            {
                UNITY_SETUP_INSTANCE_ID(input);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
                return TransformWorldToHClip(BreatheWS(TransformObjectToWorld(input.positionOS.xyz), normalWS, input.color.b));
            }

            half frag() : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                half4  color      : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS   : TEXCOORD0;
            };

            Varyings vert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings o;
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                o.positionCS = TransformWorldToHClip(BreatheWS(TransformObjectToWorld(input.positionOS.xyz), o.normalWS, input.color.b));
                return o;
            }

            half4 frag(Varyings input) : SV_Target
            {
                return half4(NormalizeNormalPerPixel(input.normalWS), 0.0);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
