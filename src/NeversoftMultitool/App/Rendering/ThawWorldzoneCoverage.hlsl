// SPDX-License-Identifier: 0BSD

#ifndef NMT_THAW_WORLDZONE_COVERAGE_HLSL
#define NMT_THAW_WORLDZONE_COVERAGE_HLSL

struct WorldzoneCoveredPoint
{
    uint DrawIndex;
    uint Depth;
    uint Flags;
    uint FlatColor;
    double WeightB;
    double WeightC;
};

struct WorldzoneShadingSample
{
    uint VertexRgba;
    float2 Uv;
    float Q;
    float Fog;
    bool Minifying;
};

// Signed edges use two's-complement (low DWORD, high DWORD), including for negative steps.
uint2 WorldzoneAddEdge(uint2 a, uint2 b)
{
    uint low = a.x + b.x;
    return uint2(low, a.y + b.y + uint(low < a.x));
}

uint2 WorldzoneSubtractEdge(uint2 a, uint2 b)
{
    return uint2(a.x - b.x, a.y - b.y - uint(a.x < b.x));
}

uint2 WorldzoneMultiplyEdgeStep(uint step, uint delta)
{
    // Form the full product from 16-bit limbs, then account for the signed step.
    uint stepLow = step & 0xFFFFu;
    uint stepHigh = step >> 16u;
    uint deltaLow = delta & 0xFFFFu;
    uint deltaHigh = delta >> 16u;
    uint first = stepLow * deltaLow;
    uint cross = stepHigh * deltaLow + (first >> 16u);
    uint middle = stepLow * deltaHigh + (cross & 0xFFFFu);
    uint low = (middle << 16u) | (first & 0xFFFFu);
    uint high = stepHigh * deltaHigh + (cross >> 16u) + (middle >> 16u);
    return uint2(low, high - (asint(step) < 0 ? delta : 0u));
}

uint2 WorldzoneStepEdge(uint2 atOrigin, uint2 step, uint2 delta)
{
    uint2 horizontal = WorldzoneMultiplyEdgeStep(step.x, delta.x);
    uint2 vertical = WorldzoneMultiplyEdgeStep(step.y, delta.y);
    return WorldzoneAddEdge(WorldzoneAddEdge(atOrigin, vertical), horizontal);
}

bool WorldzoneEdgeBelowMinimum(uint2 edge, uint minimum)
{
    return asint(edge.y) < 0 || (edge.y == 0u && edge.x < minimum);
}

double WorldzoneNonnegativeEdgeAsDouble(uint2 edge)
{
    precise double value = (double)edge.y * 4294967296.0L + (double)edge.x;
    return value;
}

uint WorldzoneRoundDepth(double z)
{
    uint depth = 0u;
    if (z >= 4294967295.0L)
    {
        depth = 0xFFFFFFFFu;
    }
    else if (z > 0.0L)
    {
        uint integral = (uint)z;
        precise double fraction = z - (double)integral;
        bool roundUp = fraction > 0.5L || (fraction == 0.5L && (integral & 1u) != 0u);
        depth = integral + uint(roundUp);
    }

    return depth;
}

uint WorldzonePackVertexColor(float4 color)
{
    uint4 channels = uint4(clamp(color, 0.0f, 255.0f));
    return channels.r | (channels.g << 8u) | (channels.b << 16u) | (channels.a << 24u);
}

WorldzoneCoveredPoint WorldzoneInterpolateDepth(ByteAddressBuffer triangles, uint baseOffset,
    uint2 edgeB, uint2 edgeC, uint2 inverseAreaBits, uint flatColor)
{
    double inverseArea = asdouble(inverseAreaBits.x, inverseAreaBits.y);
    precise double wb = WorldzoneNonnegativeEdgeAsDouble(edgeB) * inverseArea;
    precise double wc = WorldzoneNonnegativeEdgeAsDouble(edgeC) * inverseArea;
    uint4 depthAAndB = triangles.Load4(baseOffset + 80u);
    uint4 depthCAndFlags = triangles.Load4(baseOffset + 96u);
    double zA = asdouble(depthAAndB.x, depthAAndB.y);
    double zDeltaB = asdouble(depthAAndB.z, depthAAndB.w);
    double zDeltaC = asdouble(depthCAndFlags.x, depthCAndFlags.y);
    precise double z = zA + wb * zDeltaB + wc * zDeltaC;

    WorldzoneCoveredPoint coverage;
    coverage.DrawIndex = depthCAndFlags.w;
    coverage.Depth = WorldzoneRoundDepth(z);
    coverage.Flags = depthCAndFlags.z;
    coverage.FlatColor = flatColor;
    coverage.WeightB = wb;
    coverage.WeightC = wc;
    return coverage;
}

WorldzoneShadingSample WorldzoneInterpolateShading(ByteAddressBuffer triangles, uint baseOffset,
    WorldzoneCoveredPoint coverage, bool textured, bool fogEnabled, bool needsMinificationHint)
{
    double wb = coverage.WeightB;
    double wc = coverage.WeightC;
    precise float floatWb = (float)wb;
    precise float floatWc = (float)wc;
    uint flags = coverage.Flags;
    WorldzoneShadingSample sample = (WorldzoneShadingSample)0;
    sample.Q = 1.0f;

    [branch]
    if (textured)
    {
        float4 uvAAndB = asfloat(triangles.Load4(baseOffset + 112u));
        float2 uvC = asfloat(triangles.Load2(baseOffset + 128u));
        precise float2 uv = uvAAndB.xy + uvAAndB.zw * floatWb + uvC * floatWc;
        precise float q;
        bool minifying = (flags & 8u) != 0u;
        if ((flags & 1u) != 0u)
        {
            float3 qTerms = asfloat(triangles.Load3(baseOffset + 160u));
            precise double interpolatedQ = (double)qTerms.x + (double)qTerms.y * wb + (double)qTerms.z * wc;
            q = (float)interpolatedQ;
            uv /= q;
            [branch]
            if (needsMinificationHint && (flags & 4u) != 0u)
            {
                float2 dx = asfloat(triangles.Load2(baseOffset + 136u));
                float4 dyAndQSteps = asfloat(triangles.Load4(baseOffset + 144u));
                float2 size = asfloat(triangles.Load2(baseOffset + 196u));
                precise float2 texelDx = size * (dx - uv * dyAndQSteps.z);
                precise float2 texelDy = size * (dyAndQSteps.xy - uv * dyAndQSteps.w);
                precise float dxSquared = texelDx.x * texelDx.x + texelDx.y * texelDx.y;
                precise float dySquared = texelDy.x * texelDy.x + texelDy.y * texelDy.y;
                precise float qSquared = q * q;
                minifying = max(dxSquared, dySquared) > qSquared;
            }
        }
        else
        {
            float3 eyeTerms = asfloat(triangles.Load3(baseOffset + 172u));
            precise float eye = eyeTerms.x + eyeTerms.y * floatWb + eyeTerms.z * floatWc;
            q = 1.0f / eye;
        }

        sample.Uv = uv;
        sample.Q = q;
        sample.Minifying = minifying;
    }

    [branch]
    if (fogEnabled)
    {
        float3 fogTerms = asfloat(triangles.Load3(baseOffset + 184u));
        precise double fog = (double)fogTerms.x + (double)fogTerms.y * wb + (double)fogTerms.z * wc;
        sample.Fog = (float)fog;
    }

    uint color = coverage.FlatColor;
    if ((flags & 2u) != 0u)
    {
        float4 colorA = asfloat(triangles.Load4(baseOffset + 208u));
        float4 colorB = asfloat(triangles.Load4(baseOffset + 224u));
        float4 colorC = asfloat(triangles.Load4(baseOffset + 240u));
        precise float4 interpolated = colorA + colorB * floatWb + colorC * floatWc;
        color = WorldzonePackVertexColor(interpolated);
    }

    sample.VertexRgba = color;
    return sample;
}

// The 64-DWORD record contains the CPU's oriented triangle and precomputed edge and vertex deltas.
bool WorldzoneCoverPoint(ByteAddressBuffer triangles, uint baseOffset, uint2 pixel, out WorldzoneCoveredPoint coverage)
{
    coverage = (WorldzoneCoveredPoint)0;
    bool covered = false;
    uint4 bounds = triangles.Load4(baseOffset);
    if (all(pixel >= bounds.xy) && all(pixel <= bounds.zw))
    {
        uint4 minimumsAndFlatColor = triangles.Load4(baseOffset + 16u);
        uint4 areaAndInverse = triangles.Load4(baseOffset + 32u);
        uint4 originEdges = triangles.Load4(baseOffset + 48u);
        uint4 steps = triangles.Load4(baseOffset + 64u);
        uint2 delta = pixel - bounds.xy;
        uint2 edgeB = WorldzoneStepEdge(originEdges.xy, steps.xy, delta);
        uint2 edgeC = WorldzoneStepEdge(originEdges.zw, steps.zw, delta);
        uint2 edgeA = WorldzoneSubtractEdge(WorldzoneSubtractEdge(areaAndInverse.xy, edgeB), edgeC);
        covered = !(WorldzoneEdgeBelowMinimum(edgeB, minimumsAndFlatColor.x) ||
            WorldzoneEdgeBelowMinimum(edgeC, minimumsAndFlatColor.y) ||
            WorldzoneEdgeBelowMinimum(edgeA, minimumsAndFlatColor.z));
        if (covered)
        {
            coverage = WorldzoneInterpolateDepth(triangles, baseOffset, edgeB, edgeC, areaAndInverse.zw,
                minimumsAndFlatColor.w);
        }
    }

    return covered;
}

#endif
