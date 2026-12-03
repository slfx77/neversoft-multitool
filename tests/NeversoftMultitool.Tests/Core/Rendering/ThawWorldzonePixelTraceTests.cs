// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool.Tests.Core.Rendering;

public sealed class ThawWorldzonePixelTraceTests
{
    private const int Size = 16;
    private const int X = 8;
    private const int Y = 8;
    private const ulong DepthAlways = 0x3_0000;
    private const ulong DestinationAlphaSet = DepthAlways | (3UL << 14);
    private const ulong MaskRgb = 0x00FF_FFFFUL << 32;
    private const uint TextureChecksum = 0x1234_5678;
    private static readonly Ps2GsRenderMetadata Opaque = new(null, DepthAlways, null, null, null, null,
        null, null, null, null, Frame: 0)
    {
        Prim = 4,
        Zbuf = 0
    };

    [Fact]
    public void TracePreservesRejectedSampleAndDestinationAlphaDependency()
    {
        var token = TestContext.Current.CancellationToken;
        var camera = Camera();
        var texture = new GsTexture(1, 1, [128, 128, 128, 64]);
        var blend = Opaque with
        {
            Alpha = 0x54,
            Test = DestinationAlphaSet,
            Tex0 = 1UL << 34,
            TextureChecksum = TextureChecksum,
            Prim = 4 | (1UL << 6) | (1UL << 4)
        };
        var mask = Opaque with { Frame = MaskRgb, Zbuf = 1UL << 32 };
        var draws = new[]
        {
            Draw(0, 32, 0), Draw(1, 96, 32, blend, texture), Draw(2, 0, 192, mask) with { DepthTag = 2f },
            Draw(3, 64, 32, blend, texture)
        };
        var scene = Scene(draws);

        var trace = ThawWorldzoneRasterizer.TracePixel(scene, Size, 0, 0, X, Y, token, camera);

        Assert.Equal((X, Y), (trace.X, trace.Y));
        Assert.Equal(draws.Length, trace.SampleCount);
        Assert.Equal(draws.Select(draw => draw.Id), trace.Samples.Select(sample => sample.DrawId));
        Assert.Equal(draws.Select(draw => draw.DrawOrdinal), trace.Samples.Select(sample => sample.DrawOrdinal));
        Assert.All(trace.Samples, sample => Assert.Equal(0, sample.SourceTriangleIndex));
        Assert.All(trace.Samples, sample => Assert.False(sample.IsSky));

        var background = trace.Samples[0];
        Assert.Equal(0x0020_2020u, background.ResultRgba);
        Assert.NotEqual(0u, background.ResultDepth);
        var rejected = trace.Samples[1];
        Assert.Null(rejected.SourceRgba);
        Assert.Equal(WorldzoneWrites.None, rejected.Writes);
        Assert.Equal(background.ResultRgba, rejected.PreviousRgba);
        Assert.Equal(rejected.PreviousRgba, rejected.ResultRgba);
        Assert.Equal(rejected.PreviousDepth, rejected.ResultDepth);

        var alphaWrite = trace.Samples[2];
        Assert.Equal(mask, alphaWrite.State);
        Assert.Equal(2f, alphaWrite.DepthTag);
        Assert.Equal(WorldzoneWrites.Alpha, alphaWrite.Writes);
        Assert.Equal(0xC020_2020u, alphaWrite.ResultRgba);
        Assert.Equal(background.ResultDepth, alphaWrite.ResultDepth);

        var consumer = trace.Samples[3];
        Assert.Equal(blend, consumer.State);
        Assert.Null(consumer.DepthTag);
        Assert.Equal(0x2040_4040u, consumer.VertexRgba);
        Assert.Equal(0x1040_4040u, consumer.SourceRgba);
        Assert.Equal(alphaWrite.ResultRgba, consumer.PreviousRgba);
        Assert.Equal(alphaWrite.ResultDepth, consumer.PreviousDepth);
        Assert.Equal(WorldzoneWrites.Rgb | WorldzoneWrites.Alpha | WorldzoneWrites.Depth, consumer.Writes);
        Assert.Equal(0x1050_5050u, trace.FinalRgba);
        Assert.Equal(consumer.ResultRgba, trace.FinalRgba);
        Assert.Equal(consumer.Depth, trace.FinalDepth);
        Assert.Equal(consumer.ResultDepth, trace.FinalDepth);

        // Moving the alpha-only draw ahead of both blends changes which source survives DATE.
        var reordered = Scene([draws[0], draws[2], draws[1], draws[3]]);
        var opaqueFirst = ThawWorldzoneRasterizer.TracePixel(reordered, Size, 0, 0, X, Y, token, camera);
        Assert.Equal(0x1080_8080u, opaqueFirst.FinalRgba);

        var display = ThawWorldzoneRasterizer.Render(scene, Size, 0, 0, token, camera).ReadDisplay();
        Assert.Equal(0xFF50_5050u, BinaryPrimitives.ReadUInt32LittleEndian(display.AsSpan(4 * (Y * Size + X))));
    }

    [Fact]
    public void TraceCapsRetainedSamplesWithoutDroppingLaterWrites()
    {
        const int retainedLimit = 128;
        var draws = Enumerable.Range(0, retainedLimit + 2).Select(i => Draw(i, (byte)i, 128)).ToArray();
        var token = TestContext.Current.CancellationToken;

        var trace = ThawWorldzoneRasterizer.TracePixel(Scene(draws), Size, 0, 0, X, Y, token, Camera());

        Assert.Equal(draws.Length, trace.SampleCount);
        Assert.Equal(Enumerable.Range(0, retainedLimit), trace.Samples.Select(sample => sample.DrawOrdinal));
        Assert.Equal(0x807F_7F7Fu, trace.Samples[^1].ResultRgba);
        Assert.Equal(0x8081_8181u, trace.FinalRgba);
    }

    [Theory]
    [InlineData(-1, Y)]
    [InlineData(X, Size)]
    public void TraceRejectsPixelsOutsideTheViewport(int x, int y)
    {
        var token = TestContext.Current.CancellationToken;
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ThawWorldzoneRasterizer.TracePixel(Scene([Draw(0, 32, 0)]), Size, 0, 0, x, y, token, Camera()));
    }

    private static Ps2WorldzonePreparedScene Scene(Ps2WorldzonePreparedDraw[] draws) =>
        new("trace-test", WorldzoneTimeOfDay.Day, 1, draws);

    private static ThawWorldzonePerspective Camera() => new(Vector3.Zero, -Vector3.UnitZ, 90, Size, Size);

    private static Ps2WorldzonePreparedDraw Draw(int ordinal, byte gray, byte alpha,
        Ps2GsRenderMetadata? state = null, GsTexture? texture = null)
    {
        Ps2Vertex[] vertices = [Vertex(new(-2, 2, -4)), Vertex(new(2, 2, -4)), Vertex(new(0, -2, -4))];
        int[] indices = [0, 1, 2];
        return new(new Ps2WorldzoneDrawId("test", ordinal, "world", 0), ordinal, 0, vertices, indices,
            Matrix4x4.Identity, state ?? Opaque, new(state?.TextureChecksum ?? 0, "fixture", "test", "texture"),
            texture, 0, 0, default, null);

        Ps2Vertex Vertex(Vector3 position) => new(position, default, gray, gray, gray, alpha, 0, 0,
            hasNormal: false, hasColor: true, hasUV: true, isStripRestart: false);
    }
}
