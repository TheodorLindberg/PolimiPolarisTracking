Shader "Medical/UltrasoundVolumeRaymarch"
{
    Properties
    {
        _VolumeTex ("US Intensity", 3D) = "black" {}
        _CoverageTex ("US Coverage", 3D) = "black" {}
        _Opacity ("Sample Opacity", Range(0, 1)) = 0.45
        _SampleCount ("Samples", Range(16, 256)) = 128
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" }
        Cull Front
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler3D _VolumeTex;
            sampler3D _CoverageTex;
            float _Opacity;
            float _SampleCount;

            struct appdata { float4 vertex : POSITION; };
            struct v2f { float4 position : SV_POSITION; float3 localPosition : TEXCOORD0; };

            v2f vert(appdata input)
            {
                v2f output;
                output.position = UnityObjectToClipPos(input.vertex);
                output.localPosition = input.vertex.xyz;
                return output;
            }

            fixed4 frag(v2f input) : SV_Target
            {
                float3 origin = mul(unity_WorldToObject, float4(_WorldSpaceCameraPos, 1)).xyz;
                float3 direction = normalize(input.localPosition - origin);
                float3 inverseDirection = 1.0 / direction;
                float3 lower = (-0.5 - origin) * inverseDirection;
                float3 upper = (0.5 - origin) * inverseDirection;
                float3 nearValues = min(lower, upper);
                float3 farValues = max(lower, upper);
                float nearDistance = max(max(nearValues.x, nearValues.y), max(nearValues.z, 0.0));
                float farDistance = min(farValues.x, min(farValues.y, farValues.z));
                if (farDistance <= nearDistance) return 0;

                float color = 0;
                float accumulated = 0;
                [loop]
                for (int index = 0; index < 256; index++)
                {
                    if (index >= _SampleCount || accumulated > 0.98) break;
                    float distance = nearDistance + (farDistance - nearDistance) * ((index + 0.5) / _SampleCount);
                    float3 coordinate = (origin + direction * distance) + 0.5;
                    float value = tex3D(_VolumeTex, coordinate).r;
                    float coverage = tex3D(_CoverageTex, coordinate).r;
                    float alpha = value * coverage * _Opacity;
                    color += (1.0 - accumulated) * alpha * value;
                    accumulated += (1.0 - accumulated) * alpha;
                }
                return fixed4(color, color, color, accumulated);
            }
            ENDCG
        }
    }
}
