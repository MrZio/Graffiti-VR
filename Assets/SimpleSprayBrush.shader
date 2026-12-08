Shader "LabVR/SimpleSprayBrush"
{
    Properties
    {
        _MainTex ("Current paint", 2D) = "white" {}
        _OriginalTex ("Original texture", 2D) = "white" {}
        _DropletSpread ("Droplet spread", Range(0.05, 1)) = 1
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            sampler2D _OriginalTex;
            float4 _MainTex_TexelSize;
            float4 _BrushUV;
            float4 _BrushColor;
            // World-space offset per unit of U and V on the hit triangle (UV Jacobian).
            float4 _UVToWorldU;
            float4 _UVToWorldV;
            float4 _SprayDir;       // xyz: normalized spray axis
            float4 _SeedOffset;     // xyz: per-stamp random offset for droplet cells
            float _HitDistance;     // nozzle -> hit, metres
            float _Spread;          // tan of the cone's standard deviation angle
            float _Flow;            // paint amount at the reference distance for this stamp
            float _ReferenceDistance;
            float _Incidence;       // |cos| between spray axis and surface normal
            float _Grain;           // 0 = smooth airbrush, 1 = all droplets
            float _DropletSpread;   // droplet footprint relative to the unchanged soft brush
            float _DropletSize;     // metres
            float _DropletOpacity;
            float _Overspray;
            float _IsEraser;

            float4 Hash43(float3 p)
            {
                float4 p4 = frac(p.xyzx * float4(0.1031, 0.1030, 0.0973, 0.1099));
                p4 += dot(p4, p4.wzxy + 33.33);
                return frac((p4.xxyz + p4.yzzw) * p4.zywx);
            }

            float4 frag(v2f_img input) : SV_Target
            {
                float4 current = tex2D(_MainTex, input.uv);
                // Map this texel back onto the hit triangle's plane, relative to the hit point.
                float2 duv = input.uv - _BrushUV.xy;
                float3 offset = _UVToWorldU.xyz * duv.x + _UVToWorldV.xyz * duv.y;
                float along = _HitDistance + dot(offset, _SprayDir.xyz);
                if (along <= 0.001) return current;
                float3 radial = offset - _SprayDir.xyz * dot(offset, _SprayDir.xyz);
                // Angle from the spray axis; oblique hits naturally stretch into ellipses.
                float spread = length(radial) / along / _Spread;
                if (spread > 8.0) return current;

                // Paint per area falls off with the inverse square of distance and with incidence.
                float density = _Flow * _Incidence * pow(_ReferenceDistance / along, 2.0);
                float core = 1.0 - exp(-density * exp(-0.5 * spread * spread));
                float dropletSpread = spread / max(_DropletSpread, 0.05);
                float dropletCore = 1.0 - exp(-density * exp(-0.5 * dropletSpread * dropletSpread));
                float mistSpread = dropletSpread / 2.5;
                float mist = 1.0 - exp(-density * _Overspray * exp(-0.5 * mistSpread * mistSpread));

                // Droplets: random soft dots on a world-space grid, reseeded every stamp.
                float texelWorld = max(length(_UVToWorldU.xyz) * _MainTex_TexelSize.x,
                    length(_UVToWorldV.xyz) * _MainTex_TexelSize.y);
                float dropletSize = max(_DropletSize, texelWorld * 2.0);
                float3 p = (offset + _SeedOffset.xyz) / dropletSize;
                float3 cell = floor(p);
                float4 h = Hash43(cell);
                float4 h2 = Hash43(cell + 17.0);
                float radius = lerp(0.2, 0.45, h2.x);
                float3 center = cell + 0.5 + (h.xyz - 0.5) * (1.0 - 2.0 * radius);
                float mask = 1.0 - smoothstep(radius * 0.5, radius, length(p - center));
                float dropletOpacity = _DropletOpacity * lerp(0.6, 1.0, h2.y);
                float chance = saturate((dropletCore * _Grain + mist) / max(dropletOpacity, 0.01));
                if (dropletSpread > 8.0) chance = 0.0;
                float droplet = h.w < chance ? mask * dropletOpacity : 0.0;

                float coverage = saturate(core * (1.0 - _Grain) + droplet);
                if (_IsEraser > 0.5)
                    current.rgb = lerp(current.rgb, tex2D(_OriginalTex, input.uv).rgb, coverage);
                else
                    current.rgb = lerp(current.rgb, _BrushColor.rgb, coverage * saturate(_BrushColor.a));
                return current; // Preserve the surface's original transparency.
            }
            ENDCG
        }
    }
    Fallback Off
}
