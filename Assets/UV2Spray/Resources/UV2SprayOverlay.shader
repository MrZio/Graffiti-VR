Shader "LabVR/UV2SprayOverlay"
{
    Properties
    {
        _PaintMap ("Premultiplied paint (UV2)", 2D) = "black" {}
        _CoverageMap ("UV2 triangle coverage", 2D) = "white" {}
        _Smoothness ("Paint smoothness", Range(0,1)) = 0.25
        // Bit 3 lies in URP's user stencil range (bits 0-3); URP's own features use bits 4-7.
        [IntRange] _StencilBit ("Stencil bit marking painted pixels", Range(0, 15)) = 8
        [Enum(UnityEngine.Rendering.CompareFunction)] _StencilComp ("Stencil comparison", Float) = 6
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent" }
        Pass
        {
            Name "UV2Paint"
            Tags { "LightMode"="UniversalForwardOnly" }
            Cull Back ZWrite Off ZTest LEqual
            Offset -1, -1
            Blend One OneMinusSrcAlpha
            // One paint layer per pixel. Overlapping coplanar meshes (e.g. floor tiles laid with
            // overlap) are all painted, and stacking their overlays doubles the coverage. The
            // first overlay marks the pixel; later ones there are skipped. Normally only one
            // surface is visible per pixel anyway, as opaque depth hides overlays behind it.
            Stencil
            {
                Ref [_StencilBit]
                ReadMask [_StencilBit]
                WriteMask [_StencilBit]
                Comp [_StencilComp]
                Pass Replace
            }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma editor_sync_compilation
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_local _ _SPRAY_DEBUG_LINE
            #pragma multi_compile_fog
            #pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile _ DIRLIGHTMAP_COMBINED
            #pragma multi_compile _ LIGHTMAP_SHADOW_MIXING
            #pragma multi_compile _ SHADOWS_SHADOWMASK
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_PaintMap);
            SAMPLER(sampler_PaintMap);
            TEXTURE2D(_CoverageMap);
            SAMPLER(sampler_CoverageMap);
            CBUFFER_START(UnityPerMaterial)
                float4 _PaintMap_ST;
                float4 _PaintMap_TexelSize;
                half _Smoothness;
            CBUFFER_END

            // Bilinear filter that only weights texels inside UV2 triangles. Plain bilinear
            // blends island edges with the transparent gutter and shows a line at UV seams.
            half4 SamplePaint(float2 uv)
            {
                float2 st = uv * _PaintMap_TexelSize.zw - 0.5;
                float2 cell = floor(st);
                float2 f = st - cell;
                float2 uv00 = (cell + 0.5) * _PaintMap_TexelSize.xy;
                float2 dx = float2(_PaintMap_TexelSize.x, 0.0), dy = float2(0.0, _PaintMap_TexelSize.y);
                float4 w = float4((1.0 - f.x) * (1.0 - f.y), f.x * (1.0 - f.y), (1.0 - f.x) * f.y, f.x * f.y);
                w *= float4(
                    SAMPLE_TEXTURE2D(_CoverageMap, sampler_CoverageMap, uv00).r,
                    SAMPLE_TEXTURE2D(_CoverageMap, sampler_CoverageMap, uv00 + dx).r,
                    SAMPLE_TEXTURE2D(_CoverageMap, sampler_CoverageMap, uv00 + dy).r,
                    SAMPLE_TEXTURE2D(_CoverageMap, sampler_CoverageMap, uv00 + dx + dy).r);
                float total = dot(w, float4(1.0, 1.0, 1.0, 1.0));
                // None of the four covered (UV just past an island edge, or a sliver island):
                // average the covered texels in the surrounding 4x4 block, nearest weighted most.
                if (total < 0.0001)
                {
                    float4 ring = 0.0;
                    float ringWeight = 0.0;
                    [unroll] for (int y = -1; y <= 2; y++)
                    [unroll] for (int x = -1; x <= 2; x++)
                    {
                        float2 offset = float2(x, y);
                        float2 tapUV = uv00 + offset * _PaintMap_TexelSize.xy;
                        float2 d = offset - f;
                        float tapWeight = SAMPLE_TEXTURE2D(_CoverageMap, sampler_CoverageMap, tapUV).r / (dot(d, d) + 0.25);
                        ring += SAMPLE_TEXTURE2D(_PaintMap, sampler_PaintMap, tapUV) * tapWeight;
                        ringWeight += tapWeight;
                    }
                    return ringWeight > 0.0001 ? half4(ring / ringWeight) : SAMPLE_TEXTURE2D(_PaintMap, sampler_PaintMap, uv);
                }
                float4 sum =
                    SAMPLE_TEXTURE2D(_PaintMap, sampler_PaintMap, uv00) * w.x +
                    SAMPLE_TEXTURE2D(_PaintMap, sampler_PaintMap, uv00 + dx) * w.y +
                    SAMPLE_TEXTURE2D(_PaintMap, sampler_PaintMap, uv00 + dy) * w.z +
                    SAMPLE_TEXTURE2D(_PaintMap, sampler_PaintMap, uv00 + dx + dy) * w.w;
                return half4(sum / total);
            }

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv2 : TEXCOORD1;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                // Centroid: with MSAA, edge pixels are otherwise shaded at a pixel centre outside
                // the triangle, extrapolating UV2 into the empty gutter and drawing a dark seam.
                centroid float2 uv2 : TEXCOORD2;
                half4 fogAndVertexLight : TEXCOORD3;
                DECLARE_LIGHTMAP_OR_SH(lightmapUV, vertexSH, 4);
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };
            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                VertexPositionInputs position = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = position.positionCS;
                output.positionWS = position.positionWS;
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.uv2 = input.uv2;
                output.color = input.color;
                output.fogAndVertexLight = half4(ComputeFogFactor(position.positionCS.z), VertexLighting(position.positionWS, output.normalWS));
                OUTPUT_LIGHTMAP_UV(input.uv2, unity_LightmapST, output.lightmapUV);
                OUTPUT_SH(output.normalWS, output.vertexSH);
                return output;
            }
            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                #if defined(_SPRAY_DEBUG_LINE)
                    return input.color;
                #else
                    half4 paint = SamplePaint(input.uv2);
                    clip(paint.a - 0.001);
                    InputData data = (InputData)0;
                    data.positionWS = input.positionWS;
                    data.positionCS = input.positionCS;
                    data.normalWS = NormalizeNormalPerPixel(input.normalWS);
                    data.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                    #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                        data.shadowCoord = ComputeScreenPos(TransformWorldToHClip(input.positionWS));
                    #else
                        data.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                    #endif
                    data.fogCoord = input.fogAndVertexLight.x;
                    data.vertexLighting = input.fogAndVertexLight.yzw;
                    data.bakedGI = SAMPLE_GI(input.lightmapUV, input.vertexSH, data.normalWS);
                    data.shadowMask = SAMPLE_SHADOWMASK(input.lightmapUV);
                    data.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                    SurfaceData surface = (SurfaceData)0;
                    surface.albedo = saturate(paint.rgb / max(paint.a, 0.001));
                    surface.alpha = 1.0;
                    surface.smoothness = _Smoothness;
                    surface.normalTS = half3(0, 0, 1);
                    surface.occlusion = 1.0;
                    half4 lit = UniversalFragmentPBR(data, surface);
                    lit.rgb = MixFog(lit.rgb, data.fogCoord);
                    return half4(lit.rgb * paint.a, paint.a);
                #endif
            }
            ENDHLSL
        }
    }
    Fallback Off
}
