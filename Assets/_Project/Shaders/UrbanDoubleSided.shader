// Double-sided Standard-like surface shader for the Urban building visuals (Built-in Render Pipeline).
// The imported Urban meshes are single-sided and were clipped into per-section meshes without caps, so a
// destroyed section (or a thin single-sided facade panel) let the sky show through the building.
// Back faces are drawn here as a darkened "interior" (normal flipped, albedo x _InteriorTint), so the
// building reads as solid from every angle. Used only by project-side copies of the asset materials.
//
// Local breaches (BuildingBreach, set per renderer through a MaterialPropertyBlock):
//   _HoleMin/_HoleMax[i] : world-space boxes, fragments inside are clipped (= exactly the removed wall-panel colliders,
//                          so what you see open is what is open for collision);
//   _Scorch[i]           : xyz centre, w radius - soot / crack darkening around hits and hole edges.
Shader "CowMeat/UrbanDoubleSided"
{
    Properties
    {
        _Color ("Color", Color) = (1, 1, 1, 1)
        _MainTex ("Albedo", 2D) = "white" {}
        _Glossiness ("Smoothness", Range(0, 1)) = 0.5
        _Metallic ("Metallic", Range(0, 1)) = 0
        _InteriorTint ("Interior (back face) Tint", Color) = (0.32, 0.30, 0.29, 1)
        [Toggle] _BackDebug ("Debug: show back faces magenta", Float) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        LOD 300
        Cull Off

        CGPROGRAM
        #pragma surface surf Standard fullforwardshadows addshadow
        #pragma target 3.5

        sampler2D _MainTex;
        fixed4 _Color;
        fixed4 _InteriorTint;
        half _Glossiness;
        half _Metallic;
        half _BackDebug;

        #define MAX_HOLES 48
        #define MAX_SCORCH 32
        float _HoleCount;
        float4 _HoleMin[MAX_HOLES];
        float4 _HoleMax[MAX_HOLES];
        float _ScorchCount;
        float4 _Scorch[MAX_SCORCH];

        struct Input
        {
            float2 uv_MainTex;
            float3 worldPos;
            fixed facing : VFACE;
        };

        void surf (Input IN, inout SurfaceOutputStandard o)
        {
            float3 wp = IN.worldPos;
            int hc = (int)_HoleCount;
            for (int i = 0; i < MAX_HOLES; i++)
            {
                if (i >= hc) break;
                float3 lo = _HoleMin[i].xyz, hi = _HoleMax[i].xyz;
                if (all(wp > lo) && all(wp < hi)) clip(-1);
            }
            float soot = 1;
            int sc = (int)_ScorchCount;
            for (int j = 0; j < MAX_SCORCH; j++)
            {
                if (j >= sc) break;
                float d = distance(wp, _Scorch[j].xyz) / max(0.01, _Scorch[j].w);
                // dark core, ragged falloff (cheap noise from position) for a cracked / burnt look
                float n = frac(sin(dot(floor(wp * 1.3), float3(12.9898, 78.233, 37.719))) * 43758.5453);
                soot = min(soot, lerp(0.22, 1, saturate(d * d + n * 0.25 - 0.1)));
            }

            fixed4 c = tex2D(_MainTex, IN.uv_MainTex) * _Color;
            bool back = IN.facing < 0;
            o.Albedo = (back ? c.rgb * _InteriorTint.rgb : c.rgb) * soot;
            o.Normal = back ? float3(0, 0, -1) : float3(0, 0, 1);
            o.Metallic = back ? 0 : _Metallic * soot;
            o.Smoothness = back ? 0.1 : _Glossiness * soot;
            o.Emission = back ? _BackDebug * fixed3(1, 0, 1) : 0;
            o.Alpha = 1;
        }
        ENDCG
    }
    FallBack "Diffuse"
}
