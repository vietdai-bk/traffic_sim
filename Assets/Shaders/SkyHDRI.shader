// Skybox cho TrafficSim: bầu trời HDRI (trời quang + trời âm u, trộn theo mây), nhuộm màu theo giờ,
// chuyển sang nền trời đêm khi tối, đĩa mặt trời vẽ theo hướng mặt trời thật (HDRI đã xóa mặt trời gốc),
// và hòa vào màu sương mù. Mọi tham số do WorldLighting đặt mỗi frame.
Shader "TrafficSim/SkyHDRI"
{
    Properties
    {
        [NoScaleOffset] _CubeClear ("Clear sky (HDR cube)", Cube) = "grey" {}
        [NoScaleOffset] _CubeOvercast ("Overcast sky (HDR cube)", Cube) = "grey" {}
        _Overcast ("Overcast", Range(0, 1)) = 0
        _Exposure ("Exposure", Float) = 1
        _Tint ("Tint", Color) = (1, 1, 1, 1)
        _Rotation ("Rotation", Range(0, 360)) = 0
        _HorizonGlow ("Horizon glow (sunrise/sunset)", Color) = (0, 0, 0, 1)
        _NightMix ("Night mix", Range(0, 1)) = 0
        _NightZenith ("Night zenith", Color) = (0.004, 0.006, 0.016, 1)
        _NightHorizon ("Night horizon", Color) = (0.02, 0.024, 0.04, 1)
        _GroundColor ("Below horizon multiplier", Color) = (0.6, 0.6, 0.6, 1)
        _SunDir ("Sun direction (to sun)", Vector) = (0, 1, 0, 0)
        _SunColor ("Sun disk color (HDR)", Color) = (0, 0, 0, 1)
        _SunCos ("Sun disk cos(radius)", Float) = 0.99996
        _SkyFogColor ("Fog color", Color) = (0.7, 0.7, 0.7, 1)
        _SkyFog ("Fog amount", Range(0, 1)) = 0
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

            samplerCUBE _CubeClear;
            samplerCUBE _CubeOvercast;
            float _Overcast, _Exposure, _Rotation, _NightMix, _SunCos, _SkyFog;
            float4 _Tint, _HorizonGlow, _NightZenith, _NightHorizon, _GroundColor, _SunDir, _SunColor, _SkyFogColor;

            struct appdata { float4 vertex : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct v2f { float4 pos : SV_POSITION; float3 dir : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.dir = v.vertex.xyz;
                return o;
            }

            float3 RotateY(float3 d, float deg)
            {
                float r = radians(deg);
                float s = sin(r), c = cos(r);
                return float3(c * d.x - s * d.z, d.y, s * d.x + c * d.z);
            }

            half4 frag(v2f i) : SV_Target
            {
                float3 d = normalize(i.dir);
                float3 rd = RotateY(d, _Rotation);
                float3 clearSky = texCUBElod(_CubeClear, float4(rd, 0)).rgb;
                float3 overSky = texCUBElod(_CubeOvercast, float4(rd, 0)).rgb;
                float3 day = lerp(clearSky, overSky, _Overcast) * _Tint.rgb;

                // ráng chiều / bình minh: sáng ở gần chân trời, phía có mặt trời
                float3 sunFlat = normalize(float3(_SunDir.x, 0, _SunDir.z) + 1e-5);
                float3 dFlat = normalize(float3(d.x, 0, d.z) + 1e-5);
                float sunSide = saturate(dot(dFlat, sunFlat) * 0.5 + 0.5);
                float nearHorizon = saturate(1 - abs(d.y) * 3);
                day += _HorizonGlow.rgb * nearHorizon * nearHorizon * (0.35 + 0.65 * sunSide * sunSide);

                float3 night = lerp(_NightHorizon.rgb, _NightZenith.rgb, saturate(d.y * 2.5));
                float3 col = lerp(day * _Exposure, night, _NightMix);

                // dưới chân trời (khe giữa các nhà): màu dải chân trời của HDRI tối đi, để không có vệt xám cứng
                float below = smoothstep(0.0, -0.06, d.y);
                float3 hd = normalize(float3(rd.x, 0.03, rd.z));
                float3 haze = lerp(texCUBElod(_CubeClear, float4(hd, 0)).rgb, texCUBElod(_CubeOvercast, float4(hd, 0)).rgb, _Overcast) * _Tint.rgb;
                float3 ground = lerp(haze * _Exposure, _NightHorizon.rgb, _NightMix) * _GroundColor.rgb;
                col = lerp(col, ground, below);

                // đĩa mặt trời theo hướng thật, viền mềm
                float c = dot(d, normalize(_SunDir.xyz));
                col += _SunColor.rgb * smoothstep(_SunCos - 0.00004, _SunCos, c) * (1 - below);

                col = lerp(col, _SkyFogColor.rgb, _SkyFog);
                return half4(col, 1);
            }
            ENDCG
        }
    }
    Fallback Off
}
