// Mobile replacement for the Synty POLYGON Nature Biomes (Enchanted Forest) Shader Graph shaders
// (Synty/Foliage, Synty/PolygonShader, Synty/Generic_Basic) and the other vegetation used in the
// Outer Garden rainforest (Stylized Nature Bundle, Idyllic Fantasy Nature).
//
// Why: the Synty graphs are full PBR with normal maps, triplanar normals, noise colour, frosting and
// four wind layers, on alpha-clipped foliage. That is far too heavy for phones. This shader keeps the
// look (same textures) with wrapped Lambert + SH ambient, real-time main-light shadows, fog and a cheap
// sway, and supports GPU instancing (InstancedSceneryRenderer).
//
// Variants (material keywords):
//   _FOLIAGE      two textures picked by vertex colour B (Synty foliage: B=1 leaf -> _LeafMap, B=0 trunk -> _BaseMap)
//   _TRIPLANAR    world-projected: _TopMap on upward faces, _BaseMap on the sides (Synty moss/dirt lumps)
//   _EMISSION     _EmissionMap * _EmissionColor (glowing mushrooms, crystals)
//   _ALPHATEST_ON alpha clip on the base/leaf alpha
//   _WIND         sway that grows with height above the pivot (+ leaf flutter on foliage)
Shader "Jannah/Environment/Rainforest Mobile"
{
    Properties
    {
        _BaseMap("Base / Trunk / Side Map", 2D) = "white" {}
        _BaseColor("Base Color", Color) = (1,1,1,1)
        _Saturation("Saturation", Range(0, 2)) = 1
        _LeafHueTint("Recolour Green Pixels (A = on; for tree impostor cards)", Color) = (1,1,1,0)
        [Toggle(_FOLIAGE)] _Foliage("Foliage (vertex colour B picks Leaf Map)", Float) = 0
        _LeafMap("Leaf Map", 2D) = "white" {}
        _LeafColor("Leaf Color", Color) = (1,1,1,1)
        [Toggle(_TRIPLANAR)] _Triplanar("World Triplanar (Top Map on top)", Float) = 0
        _TopMap("Top Map", 2D) = "white" {}
        _TopColor("Top Color", Color) = (1,1,1,1)
        _TriplanarScale("Triplanar Texture Size (m)", Float) = 4
        _TopThreshold("Top Threshold", Range(0,1)) = 0.55
        [Toggle(_EMISSION)] _Emission("Emission", Float) = 0
        _EmissionMap("Emission Map", 2D) = "white" {}
        [HDR] _EmissionColor("Emission Color", Color) = (0,0,0,1)
        [Toggle(_ALPHATEST_ON)] _AlphaClip("Alpha Clip", Float) = 0
        _Cutoff("Alpha Cutoff", Range(0, 1)) = 0.5
        [Enum(UnityEngine.Rendering.CullMode)] _Cull("Cull", Float) = 2
        _Wrap("Light Wrap", Range(0, 1)) = 0.35
        _Ambient("Ambient Strength", Range(0, 2)) = 1
        _Translucency("Leaf Translucency", Range(0, 2)) = 0
        _TransColor("Translucency Tint (sun through leaves)", Color) = (1, 0.95, 0.6, 1)
        [Header(Volume shading)]
        _SphereNormals("Canopy Sphere Normals (0 = flat cards, 1 = round canopy)", Range(0, 1)) = 0
        _CanopyCenter("Canopy Centre Height (object space)", Float) = 5
        _GradientHeight("Base Shade Height (m above pivot)", Float) = 1
        _GradientMin("Base Shade (darkness at the foot)", Range(0, 1)) = 1
        [Toggle(_WIND)] _Wind("Wind", Float) = 0
        _WindStrength("Wind Strength (m at 1 m height)", Range(0, 0.5)) = 0.05
        _WindSpeed("Wind Speed", Range(0, 4)) = 1
        _WindHeight("Wind Reference Height (m)", Float) = 1
        _FlutterStrength("Leaf Flutter (m)", Range(0, 0.2)) = 0.02
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            float4 _LeafMap_ST;
            float4 _TopMap_ST;
            float4 _EmissionMap_ST;
            half4 _BaseColor;
            half4 _LeafColor;
            half4 _TopColor;
            half4 _EmissionColor;
            half _Saturation;
            half4 _LeafHueTint;
            float _TriplanarScale;
            half _TopThreshold;
            half _Cutoff;
            half _Wrap;
            half _Ambient;
            half _Translucency;
            half4 _TransColor;
            half _SphereNormals;
            float _CanopyCenter;
            float _GradientHeight;
            half _GradientMin;
            float _WindStrength;
            float _WindSpeed;
            float _WindHeight;
            float _FlutterStrength;
        CBUFFER_END

        // LOD cross-fade: InstancedSceneryRenderer draws an object's old and new LOD (or its appearing / vanishing
        // copy) together for a moment, on a material copy with _LOD_DISSOLVE on. Set per draw (not a material
        // property): > 0 = fading in, visible where the dither is below it; < 0 = fading out, the complementary
        // pixels. The two halves of a cross-fade cover every pixel exactly once.
        float _LodDissolve;

        void RF_LodDissolve(float4 positionCS)
        {
            #if defined(_LOD_DISSOLVE)
                float d = frac(52.9829189 * frac(dot(floor(positionCS.xy), float2(0.06711056, 0.00583715))));
                clip(_LodDissolve > 0 ? _LodDissolve - d : d + _LodDissolve);
            #endif
        }

        TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
        TEXTURE2D(_LeafMap); SAMPLER(sampler_LeafMap);
        TEXTURE2D(_TopMap); SAMPLER(sampler_TopMap);
        TEXTURE2D(_EmissionMap); SAMPLER(sampler_EmissionMap);

        // World-space sway. Grows with the square of height above the object's pivot, so trunks stay
        // planted, and each object gets its own phase from its world position.
        float3 RF_Wind(float3 positionOS, float3 normalOS, float4 color)
        {
            float3 positionWS = TransformObjectToWorld(positionOS);
            #if defined(_WIND)
                float3 pivotWS = TransformObjectToWorld(float3(0, 0, 0));
                float h = max(0.0, positionWS.y - pivotWS.y) / max(_WindHeight, 0.01);
                float bend = h * h;
                float phase = dot(pivotWS.xz, float2(0.13, 0.21));
                float t = _Time.y * _WindSpeed + phase;
                float2 sway = float2(sin(t) + 0.35 * sin(t * 2.3 + 1.7), 0.5 * cos(t * 0.8 + 0.4));
                positionWS.xz += sway * (_WindStrength * bend);
                #if defined(_FOLIAGE)
                    float leaf = color.b;
                #else
                    float leaf = 1.0;
                #endif
                float flutter = sin(_Time.y * _WindSpeed * 6.0 + dot(positionWS, float3(1.7, 2.3, 1.3)));
                positionWS += TransformObjectToWorldNormal(normalOS) * (flutter * _FlutterStrength * leaf * saturate(h));
            #endif
            return positionWS;
        }

        half3 RF_Saturate(half3 c)
        {
            half l = dot(c, half3(0.299, 0.587, 0.114));
            return max(0, lerp(l.xxx, c, _Saturation));
        }

        // Albedo + alpha for the main surface.
        half4 RF_Albedo(float2 uv, float2 uvLeaf, float3 positionWS, float3 normalWS, half4 vcolor)
        {
            #if defined(_TRIPLANAR)
                float3 w = pow(abs(normalWS), 4.0);
                w /= max(w.x + w.y + w.z, 1e-4);
                float2 uvX = positionWS.zy / _TriplanarScale;
                float2 uvY = positionWS.xz / _TriplanarScale;
                float2 uvZ = positionWS.xy / _TriplanarScale;
                half4 side = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uvX) * w.x
                           + SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uvY) * w.y
                           + SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uvZ) * w.z;
                side *= _BaseColor;
                half4 top = SAMPLE_TEXTURE2D(_TopMap, sampler_TopMap, uvY) * _TopColor;
                half topMask = smoothstep(_TopThreshold - 0.15, _TopThreshold + 0.15, normalWS.y);
                return half4(lerp(side.rgb, top.rgb, topMask), 1);
            #elif defined(_FOLIAGE)
                half4 trunk = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv) * _BaseColor;
                half4 leaf = SAMPLE_TEXTURE2D(_LeafMap, sampler_LeafMap, uvLeaf);
                leaf.rgb = RF_Saturate(leaf.rgb) * _LeafColor.rgb;
                half isLeaf = step(0.5, vcolor.b);
                half4 c = lerp(half4(trunk.rgb, 1), leaf, isLeaf);
                return c;
            #else
                half4 c = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv);
                // Impostor cards of coloured trees: recolour only the green (leaf) pixels, keep brown trunks.
                half greenness = saturate((c.g - max(c.r, c.b)) * 8.0) * _LeafHueTint.a;
                half lum = dot(c.rgb, half3(0.299, 0.587, 0.114));
                c.rgb = lerp(c.rgb, lum * _LeafHueTint.rgb, greenness);
                c.rgb = RF_Saturate(c.rgb) * _BaseColor.rgb;
                return c;
            #endif
        }

        half RF_Alpha(float2 uv, float2 uvLeaf, half4 vcolor)
        {
            #if defined(_FOLIAGE)
                half leafA = SAMPLE_TEXTURE2D(_LeafMap, sampler_LeafMap, uvLeaf).a;
                return lerp(1.0, leafA, step(0.5, vcolor.b));
            #else
                return SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv).a;
            #endif
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma shader_feature_local _FOLIAGE
            #pragma shader_feature_local _TRIPLANAR
            #pragma shader_feature_local _EMISSION
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma shader_feature_local _WIND
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #pragma multi_compile_local_fragment _ _LOD_DISSOLVE

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 uv : TEXCOORD0; // xy base, zw leaf
                float3 positionWS : TEXCOORD1;
                float3 normalWS : TEXCOORD2;
                half4 color : TEXCOORD3;
                half fogFactor : TEXCOORD4;
                half3 sh : TEXCOORD5;
                float4 shape : TEXCOORD6; // xyz: direction from the canopy centre (round shading), w: height above the foot (0..1)
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 positionWS = RF_Wind(input.positionOS.xyz, input.normalOS, input.color);
                o.positionWS = positionWS;
                o.positionCS = TransformWorldToHClip(positionWS);
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                o.uv.xy = TRANSFORM_TEX(input.uv, _BaseMap);
                o.uv.zw = TRANSFORM_TEX(input.uv, _LeafMap);
                o.color = input.color;
                o.fogFactor = ComputeFogFactor(o.positionCS.z);

                // Volume: leaves take their light from a rounded canopy instead of their own flat cards, so a tree
                // reads as a lit ball of leaves with a bright sunny side and a shaded inside/underside.
                float3 pivotWS = TransformObjectToWorld(float3(0, 0, 0));
                float3 centreWS = TransformObjectToWorld(float3(0, _CanopyCenter, 0));
                float3 sphereDir = normalize(positionWS - centreWS + float3(0, 0.001, 0));
                #if defined(_FOLIAGE)
                    half leaf = step(0.5, input.color.b);
                #else
                    half leaf = 1.0;
                #endif
                o.shape.xyz = sphereDir * (_SphereNormals * leaf);
                o.shape.w = saturate((positionWS.y - pivotWS.y) / max(_GradientHeight, 0.01));
                float3 shN = normalize(lerp(o.normalWS, sphereDir, _SphereNormals * leaf));
                o.sh = SampleSH(shN);
                return o;
            }

            half4 Frag(Varyings input, half facing : VFACE) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                RF_LodDissolve(input.positionCS);
                float3 geoN = normalize(input.normalWS) * (facing > 0 ? 1.0 : -1.0);
                half sphereAmount = length(input.shape.xyz);
                float3 normalWS = normalize(lerp(geoN, input.shape.xyz / max(sphereAmount, 1e-4), sphereAmount));
                half4 albedo = RF_Albedo(input.uv.xy, input.uv.zw, input.positionWS, geoN, input.color);
                #if defined(_ALPHATEST_ON)
                    clip(RF_Alpha(input.uv.xy, input.uv.zw, input.color) - _Cutoff);
                #endif

                float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                half ndl = dot(normalWS, mainLight.direction);
                half diffuse = saturate((ndl + _Wrap) / (1.0 + _Wrap));
                half atten = mainLight.shadowAttenuation * mainLight.distanceAttenuation;
                // Darker at the foot (grass roots, trunk bases, undersides): contact shade that ties things to the ground.
                half baseShade = lerp(_GradientMin, 1.0, input.shape.w);
                half3 color = albedo.rgb * (mainLight.color * diffuse * atten * lerp(1.0, baseShade, 0.5) + input.sh * _Ambient * baseShade);

                #if defined(_FOLIAGE)
                    half leafMask = step(0.5, input.color.b);
                #else
                    half leafMask = 1.0;
                #endif
                // Sun shining through the leaves toward the camera: a warm glow on back-lit foliage.
                half3 viewDir = GetWorldSpaceNormalizeViewDir(input.positionWS);
                half back = saturate(dot(viewDir, -mainLight.direction));
                half trans = (pow(back, 3.0) + 0.25 * saturate(-ndl)) * _Translucency * leafMask;
                color += albedo.rgb * _TransColor.rgb * mainLight.color * trans * atten;

                #if defined(_EMISSION)
                    color += SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, input.uv.xy).rgb * _EmissionColor.rgb;
                #endif

                color = MixFog(color, input.fogFactor);
                return half4(color, 1);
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
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma shader_feature_local _FOLIAGE
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma shader_feature_local _WIND
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #pragma multi_compile_local_fragment _ _LOD_DISSOLVE

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings { float4 positionCS : SV_POSITION; float4 uv : TEXCOORD0; half4 color : TEXCOORD1; };

            Varyings ShadowVert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings o;
                float3 positionWS = RF_Wind(input.positionOS.xyz, input.normalOS, input.color);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
                #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                    float3 lightDirectionWS = normalize(_LightPosition - positionWS);
                #else
                    float3 lightDirectionWS = _LightDirection;
                #endif
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS));
                o.positionCS = ApplyShadowClamping(positionCS);
                o.uv.xy = TRANSFORM_TEX(input.uv, _BaseMap);
                o.uv.zw = TRANSFORM_TEX(input.uv, _LeafMap);
                o.color = input.color;
                return o;
            }
            half4 ShadowFrag(Varyings input) : SV_Target
            {
                RF_LodDissolve(input.positionCS);
                #if defined(_ALPHATEST_ON)
                    clip(RF_Alpha(input.uv.xy, input.uv.zw, input.color) - _Cutoff);
                #endif
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma shader_feature_local _FOLIAGE
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma shader_feature_local _WIND
            #pragma multi_compile_instancing
            #pragma multi_compile_local_fragment _ _LOD_DISSOLVE

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings { float4 positionCS : SV_POSITION; float4 uv : TEXCOORD0; half4 color : TEXCOORD1; };

            Varyings DepthVert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings o;
                o.positionCS = TransformWorldToHClip(RF_Wind(input.positionOS.xyz, input.normalOS, input.color));
                o.uv.xy = TRANSFORM_TEX(input.uv, _BaseMap);
                o.uv.zw = TRANSFORM_TEX(input.uv, _LeafMap);
                o.color = input.color;
                return o;
            }
            half DepthFrag(Varyings input) : SV_Target
            {
                RF_LodDissolve(input.positionCS);
                #if defined(_ALPHATEST_ON)
                    clip(RF_Alpha(input.uv.xy, input.uv.zw, input.color) - _Cutoff);
                #endif
                return input.positionCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex DNVert
            #pragma fragment DNFrag
            #pragma shader_feature_local _FOLIAGE
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma shader_feature_local _WIND
            #pragma multi_compile_instancing
            #pragma multi_compile_local_fragment _ _LOD_DISSOLVE

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings { float4 positionCS : SV_POSITION; float4 uv : TEXCOORD0; half4 color : TEXCOORD1; float3 normalWS : TEXCOORD2; };

            Varyings DNVert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings o;
                o.positionCS = TransformWorldToHClip(RF_Wind(input.positionOS.xyz, input.normalOS, input.color));
                o.uv.xy = TRANSFORM_TEX(input.uv, _BaseMap);
                o.uv.zw = TRANSFORM_TEX(input.uv, _LeafMap);
                o.color = input.color;
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return o;
            }
            half4 DNFrag(Varyings input, half facing : VFACE) : SV_Target
            {
                RF_LodDissolve(input.positionCS);
                #if defined(_ALPHATEST_ON)
                    clip(RF_Alpha(input.uv.xy, input.uv.zw, input.color) - _Cutoff);
                #endif
                float3 n = NormalizeNormalPerPixel(input.normalWS * (facing > 0 ? 1.0 : -1.0));
                return half4(n, 0.0);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
