// Revision09 weather: cloud layer on a camera-centred dome (WeatherDirector). Unlit, no fog (the dome sits near the far
// plane, scene fog would wash it out), drawn after the skybox and behind every object (depth-tested, no depth write).
// Coverage thresholds a tiling noise texture; clouds fade out toward the horizon.
Shader "CowMeat/CloudDome"
{
    Properties
    {
        _MainTex ("Noise", 2D) = "white" {}
        _Color ("Cloud colour (a = opacity)", Color) = (0.55, 0.57, 0.6, 0.8)
        _Shade ("Underside shade colour", Color) = (0.35, 0.37, 0.4, 1)
        _Coverage ("Coverage", Range(0, 1)) = 0.8
        _Scroll ("Scroll (xy)", Vector) = (0.004, 0.001, 0, 0)
    }
    SubShader
    {
        Tags { "Queue" = "Transparent-400" "RenderType" = "Transparent" "IgnoreProjector" = "True" "PreviewType" = "Skybox" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Cull Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            fixed4 _Color, _Shade;
            float _Coverage;
            float4 _Scroll;

            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float up : TEXCOORD1; };

            v2f vert (appdata_base v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.texcoord, _MainTex) + _Scroll.xy * _Time.y;
                o.up = normalize(v.vertex.xyz).y; // object space of the sphere = direction from the camera
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed n = tex2D(_MainTex, i.uv).r;
                fixed a = saturate((n - (1.0 - _Coverage)) * 3.0 + _Coverage * 0.25);
                a *= saturate((i.up - 0.015) * 6.0); // none below the horizon, soft toward it
                fixed4 c = lerp(_Shade, _Color, saturate(n * 1.2 - 0.1));
                c.a = a * _Color.a;
                return c;
            }
            ENDCG
        }
    }
    FallBack Off
}
