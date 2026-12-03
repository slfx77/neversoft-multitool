// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Ordered coverage and framebuffer effects at one pixel of the requested viewport.</summary>
internal sealed class ThawWorldzonePixelTrace(int x, int y)
{
    private const int MaximumSamples = 128;
    private readonly List<ThawWorldzonePixelSample> _samples = [];
    private Ps2WorldzonePreparedDraw? _draw;
    private bool _isSky;

    internal int X { get; } = x;
    internal int Y { get; } = y;
    internal IReadOnlyList<ThawWorldzonePixelSample> Samples => _samples;
    internal bool CanRetainSample => _samples.Count < MaximumSamples;
    internal int SampleCount { get; private set; }
    internal uint FinalRgba { get; private set; }
    internal uint FinalDepth { get; private set; }
    internal int MissingTextureDraws { get; private set; }

    internal void BeginDraw(Ps2WorldzonePreparedDraw draw, bool isSky)
    {
        _draw = draw;
        _isSky = isSky;
    }

    internal void Record(int sourceTriangleIndex, Vector2 uv, float textureQ, float fog, uint vertexRgba, uint? sourceRgba, uint depth,
        uint previousRgba, uint previousDepth, uint resultRgba, uint resultDepth, WorldzoneWrites writes)
    {
        SampleCount++;
        if (!CanRetainSample)
        {
            return;
        }

        var draw = _draw ?? throw new InvalidOperationException("A pixel trace requires its source draw.");
        _samples.Add(new ThawWorldzonePixelSample(draw.Id, draw.DrawOrdinal, sourceTriangleIndex, _isSky, draw.State, draw.DepthTag,
            uv, textureQ, fog, vertexRgba, sourceRgba, depth,
            previousRgba, previousDepth, resultRgba, resultDepth, writes));
    }

    internal void Complete(uint rgba, uint depth, int missingTextureDraws)
    {
        FinalRgba = rgba;
        FinalDepth = depth;
        MissingTextureDraws = missingTextureDraws;
        _draw = null;
    }
}

/// <summary>One geometrically covered sample. RGB occupies the low three bytes of each color word.</summary>
/// <remarks>SourceRgba is absent if frame format, DATE or depth rejects the sample before texture and fog.</remarks>
internal readonly record struct ThawWorldzonePixelSample(
    Ps2WorldzoneDrawId DrawId, int DrawOrdinal, int SourceTriangleIndex, bool IsSky, Ps2GsRenderMetadata State, float? DepthTag,
    Vector2 Uv, float TextureQ, float Fog,
    uint VertexRgba, uint? SourceRgba, uint Depth, uint PreviousRgba, uint PreviousDepth,
    uint ResultRgba, uint ResultDepth, WorldzoneWrites Writes);
