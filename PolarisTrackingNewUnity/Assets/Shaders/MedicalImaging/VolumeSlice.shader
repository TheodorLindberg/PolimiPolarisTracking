Shader "Medical/VolumeSlice"
{
    Properties
    {
        _VolumeTex ("Volume", 3D) = "black" {}
        _Slice ("Slice", Range(0, 1)) = 0.5
        _Axis ("Axis", Float) = 2
        _WindowCenter ("Window Center", Float) = 0
        _WindowWidth ("Window Width", Float) = 1000
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" }
        Cull Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler3D _VolumeTex;
            float _Slice;
            float _Axis;
            float _UseWorldPlane;
            float _WindowCenter;
            float _WindowWidth;
            float4x4 _VolumeWorldToLocal;

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 position : SV_POSITION; float2 uv : TEXCOORD0; float3 world : TEXCOORD1; };

            v2f vert(appdata input)
            {
                v2f output;
                output.position = UnityObjectToClipPos(input.vertex);
                output.uv = input.uv;
                output.world = mul(unity_ObjectToWorld, input.vertex).xyz;
                return output;
            }

            fixed4 frag(v2f input) : SV_Target
            {
                float3 coordinate = _Axis < 0.5 ? float3(_Slice, input.uv.x, input.uv.y) :
                                    (_Axis < 1.5 ? float3(input.uv.x, _Slice, input.uv.y) :
                                                   float3(input.uv.x, input.uv.y, _Slice));
                if (_UseWorldPlane > 0.5)
                {
                    coordinate = mul(_VolumeWorldToLocal, float4(input.world, 1)).xyz + 0.5;
                    clip(min(coordinate, 1.0 - coordinate));
                }
                float value = tex3D(_VolumeTex, coordinate).r;
                float grayscale = saturate((value - (_WindowCenter - _WindowWidth * 0.5)) / max(_WindowWidth, 0.0001));
                return fixed4(grayscale, grayscale, grayscale, 1);
            }
            ENDCG
        }
    }
}
