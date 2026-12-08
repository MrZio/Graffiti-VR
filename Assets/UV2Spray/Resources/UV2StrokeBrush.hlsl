#ifndef UV2_STROKE_BRUSH_INCLUDED
#define UV2_STROKE_BRUSH_INCLUDED

// Marker/eraser stamp: a world-space capsule from the previous to the current contact
// point, rasterized into UV2 like the spray. Being world-space, a stroke continues across
// UV islands and neighbouring objects, and fast movement leaves no gaps.
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

float4 _BrushColor, _StrokeStart, _StrokeEnd, _HitNormal;
float _StrokeRadius, _StrokeSoftness, _SurfaceDepth;

struct StrokeAttributes
{
    float4 positionOS : POSITION;
    float3 normalOS : NORMAL;
    float2 uv2 : TEXCOORD1;
};
struct StrokeVaryings
{
    float4 positionCS : SV_POSITION;
    float3 positionWS : TEXCOORD0;
    float3 normalWS : TEXCOORD1;
};

StrokeVaryings StrokeVert(StrokeAttributes input)
{
    StrokeVaryings output;
    output.positionCS = float4(input.uv2 * 2.0 - 1.0, 0.5, 1.0);
    #if UNITY_UV_STARTS_AT_TOP
        output.positionCS.y = -output.positionCS.y;
    #endif
    output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
    output.normalWS = TransformObjectToWorldNormal(input.normalOS);
    return output;
}

// Stroke coverage in 0-1 for this texel.
float StrokeAlpha(StrokeVaryings input)
{
    float3 p = input.positionWS;
    // Stay on the touched surface: near its plane and facing the same way (no thin-wall bleed).
    clip(_SurfaceDepth - abs(dot(p - _StrokeEnd.xyz, _HitNormal.xyz)));
    clip(dot(normalize(input.normalWS), _HitNormal.xyz) - 0.25);
    float3 ab = _StrokeEnd.xyz - _StrokeStart.xyz;
    float t = saturate(dot(p - _StrokeStart.xyz, ab) / max(dot(ab, ab), 1e-10));
    float d = length(p - (_StrokeStart.xyz + ab * t));
    clip(_StrokeRadius - d);
    return saturate(_BrushColor.a) * (1.0 - smoothstep(_StrokeRadius * (1.0 - _StrokeSoftness), _StrokeRadius, d));
}

half4 MarkerFrag(StrokeVaryings input) : SV_Target
{
    float alpha = StrokeAlpha(input);
    return half4(_BrushColor.rgb * alpha, alpha);
}

// Roller: the band swept by the roller's contact line between two frames. _Quad0/_Quad1 are
// the previous line's ends, _Quad2/_Quad3 the current line's (same order). _StrokeRadius is
// half the contact patch thickness, so a stationary roller still prints a narrow strip.
float4 _Quad0, _Quad1, _Quad2, _Quad3;

float SegmentDistance(float3 p, float3 a, float3 b)
{
    float3 ab = b - a;
    float t = saturate(dot(p - a, ab) / max(dot(ab, ab), 1e-10));
    return length(p - (a + ab * t));
}

bool InTriangle(float3 p, float3 a, float3 b, float3 c, float3 n)
{
    // Same side of all three edges, measured along the surface normal.
    float s0 = dot(cross(b - a, p - a), n);
    float s1 = dot(cross(c - b, p - b), n);
    float s2 = dot(cross(a - c, p - c), n);
    return (s0 >= 0.0 && s1 >= 0.0 && s2 >= 0.0) || (s0 <= 0.0 && s1 <= 0.0 && s2 <= 0.0);
}

float RollerAlpha(StrokeVaryings input)
{
    float3 n = _HitNormal.xyz;
    clip(_SurfaceDepth - abs(dot(input.positionWS - _Quad3.xyz, n)));
    clip(dot(normalize(input.normalWS), n) - 0.25);
    // Measure on the contact plane so surface relief does not thin the band.
    float3 p = input.positionWS - n * dot(input.positionWS - _Quad3.xyz, n);
    float3 a = _Quad0.xyz, b = _Quad1.xyz, c = _Quad3.xyz, d = _Quad2.xyz;
    float dist = 0.0;
    // Split along a diagonal; also covers the twisted case where the roller rotated in-plane.
    if (!InTriangle(p, a, b, c, n) && !InTriangle(p, a, c, d, n) &&
        !InTriangle(p, a, b, d, n) && !InTriangle(p, b, c, d, n))
    {
        dist = min(min(SegmentDistance(p, a, b), SegmentDistance(p, b, c)),
                   min(SegmentDistance(p, c, d), SegmentDistance(p, d, a)));
    }
    clip(_StrokeRadius - dist);
    return saturate(_BrushColor.a) * (1.0 - smoothstep(_StrokeRadius * (1.0 - _StrokeSoftness), _StrokeRadius, dist));
}

half4 RollerFrag(StrokeVaryings input) : SV_Target
{
    float alpha = RollerAlpha(input);
    return half4(_BrushColor.rgb * alpha, alpha);
}

// Used with Blend Zero OneMinusSrcAlpha: scales premultiplied paint towards transparent.
half4 EraseFrag(StrokeVaryings input) : SV_Target
{
    return half4(0.0, 0.0, 0.0, StrokeAlpha(input));
}

#endif
