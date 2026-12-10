// Grayscale (R8) ultrasound texture, visible from both sides.
// Black is drawn black, which looks transparent on the HoloLens display,
// so the dark background of the US image disappears.
// Includes the single-pass-instanced stereo macros needed on HoloLens 2.
Shader "Unlit/UsGray"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "black" {}
        _Gain ("Gain", Range(0.5, 3)) = 1.2
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Cull Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            sampler2D _MainTex;
            float _Gain;

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed g = saturate(tex2D(_MainTex, i.uv).r * _Gain);
                return fixed4(g, g, g, 1);
            }
            ENDCG
        }
    }
}
