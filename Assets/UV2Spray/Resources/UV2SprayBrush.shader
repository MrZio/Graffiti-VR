Shader "LabVR/UV2SprayBrush"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            // Paint texture stores premultiplied RGB and accumulated coverage in A.
            Blend One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 3.0
            #pragma editor_sync_compilation
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            float4 _BrushColor, _Nozzle, _Direction, _HitPoint, _HitNormal, _Seed;
            float _SurfaceDepth, _MaxDistance, _Spread, _Flow, _ReferenceDistance;
            float _Grain, _DropletSpread, _DropletSize, _DropletOpacity, _Overspray;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv2 : TEXCOORD1;
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
            };
            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = float4(input.uv2 * 2.0 - 1.0, 0.5, 1.0);
                #if UNITY_UV_STARTS_AT_TOP
                    output.positionCS.y = -output.positionCS.y;
                #endif
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return output;
            }
            float4 Hash43(float3 p)
            {
                float4 h = frac(p.xyzx * float4(0.1031, 0.1030, 0.0973, 0.1099));
                h += dot(h, h.wzxy + 33.33);
                return frac((h.xxyz + h.yzzw) * h.zywx);
            }
            half4 Frag(Varyings input) : SV_Target
            {
                float3 fromNozzle = input.positionWS - _Nozzle.xyz;
                float along = dot(fromNozzle, _Direction.xyz);
                clip(along - 0.001);
                clip(_MaxDistance - length(fromNozzle));
                clip(_SurfaceDepth - abs(dot(input.positionWS - _HitPoint.xyz, _HitNormal.xyz)));
                float incidence = dot(normalize(input.normalWS), -_Direction.xyz);
                clip(incidence - 0.001);
                float3 radial = fromNozzle - along * _Direction.xyz;
                float spread = length(radial) / max(along * _Spread, 0.00001);
                clip(8.0 - spread);
                float density = _Flow * incidence * pow(_ReferenceDistance / max(along, 0.01), 2.0);
                float core = 1.0 - exp(-density * exp(-0.5 * spread * spread));
                float dotSpread = spread / max(_DropletSpread, 0.05);
                float dotCore = 1.0 - exp(-density * exp(-0.5 * dotSpread * dotSpread));
                float mist = 1.0 - exp(-density * _Overspray * exp(-0.5 * pow(dotSpread / 2.5, 2.0)));
                // Size is uniform per stamp (set by C#, already clamped to texel density). A
                // per-pixel size would give each UV island its own grid and break dots at seams.
                float size = _DropletSize;
                // World grid is shared by islands, so seams do not reset droplet placement.
                float3 p = (input.positionWS + _Seed.xyz) / max(size, 0.0001);
                float3 cell = floor(p);
                float4 h = Hash43(cell), h2 = Hash43(cell + 17.0);
                float radius = lerp(0.2, 0.45, h2.x);
                float3 center = cell + 0.5 + (h.xyz - 0.5) * (1.0 - 2.0 * radius);
                float mask = 1.0 - smoothstep(radius * 0.5, radius, length(p - center));
                float opacity = _DropletOpacity * lerp(0.6, 1.0, h2.y);
                float chance = saturate((dotCore * _Grain + mist) / max(opacity, 0.01));
                float droplet = dotSpread < 8.0 && h.w < chance ? mask * opacity : 0.0;
                float alpha = saturate(core * (1.0 - _Grain) + droplet) * saturate(_BrushColor.a);
                return half4(_BrushColor.rgb * alpha, alpha);
            }
            ENDHLSL
        }
        // Pass 1: marks texels covered by UV2 triangles, so the overlay can ignore the
        // empty gutter between islands when filtering.
        Pass
        {
            Name "Coverage"
            Cull Off ZWrite Off ZTest Always
            Blend Off
            HLSLPROGRAM
            #pragma target 3.0
            #pragma editor_sync_compilation
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv2 : TEXCOORD1;
            };
            float4 Vert(Attributes input) : SV_POSITION
            {
                float4 positionCS = float4(input.uv2 * 2.0 - 1.0, 0.5, 1.0);
                #if UNITY_UV_STARTS_AT_TOP
                    positionCS.y = -positionCS.y;
                #endif
                return positionCS;
            }
            half4 Frag() : SV_Target { return 1.0; }
            ENDHLSL
        }
        // Pass 2: marker stroke, premultiplied over existing paint.
        Pass
        {
            Name "Marker"
            Cull Off ZWrite Off ZTest Always
            Blend One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 3.0
            #pragma editor_sync_compilation
            #pragma vertex StrokeVert
            #pragma fragment MarkerFrag
            #include "UV2StrokeBrush.hlsl"
            ENDHLSL
        }
        // Pass 3: eraser. Removes UV2 paint only; the original material is never changed.
        Pass
        {
            Name "Erase"
            Cull Off ZWrite Off ZTest Always
            Blend Zero OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 3.0
            #pragma editor_sync_compilation
            #pragma vertex StrokeVert
            #pragma fragment EraseFrag
            #include "UV2StrokeBrush.hlsl"
            ENDHLSL
        }
        // Pass 4: paint roller, the band swept by the contact line, premultiplied over existing paint.
        Pass
        {
            Name "Roller"
            Cull Off ZWrite Off ZTest Always
            Blend One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 3.0
            #pragma editor_sync_compilation
            #pragma vertex StrokeVert
            #pragma fragment RollerFrag
            #include "UV2StrokeBrush.hlsl"
            ENDHLSL
        }
    }
    Fallback Off
}
