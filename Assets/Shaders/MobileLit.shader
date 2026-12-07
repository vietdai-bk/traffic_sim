// Shader cho scene mobile: ánh sáng tính ở đỉnh (mặt trời + SH), một texture, sương mù. Không bóng, không phản chiếu.
// Màu đỉnh: rgb = màu đã nướng (sRGB), a = mức nhuộm _BaseColor (1 = sơn xe / cảnh, 0 = giữ màu nướng).
// Tên property giống URP Lit để WorldLighting, TrafficLight và VehicleFactory dùng được ngay.
Shader "TrafficSim/MobileLit"
{
    Properties
    {
        [MainTexture] _BaseMap ("Base map", 2D) = "white" {}
        [MainColor] _BaseColor ("Base color", Color) = (1, 1, 1, 1)
        [NoScaleOffset] _EmissionMap ("Emission map", 2D) = "white" {}
        [HDR] _EmissionColor ("Emission", Color) = (0, 0, 0, 1)
        _Smoothness ("Smoothness (không dùng, WorldLighting ghi vào)", Range(0, 1)) = 0
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #pragma multi_compile_local_fragment _ _EMISSION
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
            TEXTURE2D(_EmissionMap); SAMPLER(sampler_EmissionMap);
            float4 _BaseMap_ST;
            UNITY_INSTANCING_BUFFER_START(Props)
                UNITY_DEFINE_INSTANCED_PROP(float4, _BaseColor)
                UNITY_DEFINE_INSTANCED_PROP(float4, _EmissionColor)
            UNITY_INSTANCING_BUFFER_END(Props)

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
                float2 uv : TEXCOORD0;
                half4 lit : TEXCOORD1; // rgb = ánh sáng * màu, a = fog
                half3 emission : TEXCOORD2;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                half3 n = TransformObjectToWorldNormal(v.normalOS);
                Light sun = GetMainLight();
                half3 light = sun.color * saturate(dot(n, sun.direction)) + max(0, SampleSH(n));
                half3 tint = lerp(half3(1, 1, 1), (half3)UNITY_ACCESS_INSTANCED_PROP(Props, _BaseColor).rgb, v.color.a);
                o.lit = half4(light * tint * v.color.rgb * v.color.rgb, ComputeFogFactor(o.positionCS.z)); // bình phương ≈ sRGB → linear
                o.emission = (half3)UNITY_ACCESS_INSTANCED_PROP(Props, _EmissionColor).rgb;
                o.uv = v.uv * _BaseMap_ST.xy + _BaseMap_ST.zw;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half3 c = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).rgb * i.lit.rgb;
                #if defined(_EMISSION)
                c += i.emission * SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, i.uv).rgb;
                #else
                c += i.emission;
                #endif
                return half4(MixFog(c, i.lit.a), 1);
            }
            ENDHLSL
        }
    }
}
