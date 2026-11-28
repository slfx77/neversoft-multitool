using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Ps2WorldzoneSourceKickTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OriginalPositionWAndUploadOrderSurvivePreparationWithoutChangingTriangleParity(bool shortPositions)
    {
        uint[] words = [0x8000, 0x8020, 0x20, 0, 0x8000, 0x20, 0];
        var bytes = Batch(shortPositions, words);
        var vertices = Ps2GeomVifVertexDecoder.ExtractVerticesFromVif(bytes, 0, bytes.Length,
            new Vector3(10, 20, 30), out var starts);
        var draw = Prepare(vertices, starts);

        Assert.Equal(words.Select(static word => (uint?)word),
            draw.Vertices.ToArray().Select(static vertex => vertex.SourcePositionW));
        Assert.Equal(new[] { 0 }, draw.SourceBatchStarts.ToArray());
        Assert.Equal(new[] { 0, 1, 2, 2, 1, 3, 4, 3, 5, 4, 5, 6 }, draw.Indices.ToArray());
        // The two live comparison values intentionally disagree with even/odd kick parity.
        Assert.Equal(0x20u, draw.Vertices.Span[2].SourcePositionW);
        Assert.Equal(0u, draw.Vertices.Span[3].SourcePositionW);
        Assert.True(draw.Vertices.Span[4].IsStripRestart);
        Assert.False(draw.Vertices.Span[5].IsStripRestart);
        Assert.Equal(vertices.Select(static vertex => vertex.Position),
            draw.Vertices.ToArray().Select(static vertex => vertex.Position));
        Assert.Equal(new Vector3(10.125f, 20.0625f, 30), draw.Vertices.Span[2].Position);

        // The odd kick's portable triangle swaps its first two indices; the upload did not.
        var kick = draw.Indices.Span[5];
        Assert.Equal(3, kick);
        Assert.Equal(new[] { 1, 2, 3 }, new[] { kick - 2, kick - 1, kick });
        Assert.Equal(0u, draw.Vertices.Span[kick].SourcePositionW);

        vertices[2] = default;
        starts[0] = 99;
        Array.Clear(bytes);
        Assert.Equal(0x20u, draw.Vertices.Span[2].SourcePositionW);
        Assert.Equal(0, draw.SourceBatchStarts.Span[0]);
    }

    [Fact]
    public void FullWidthWIsPreservedWithoutInferringAdcFromOtherBits()
    {
        uint[] words = [0x12348000, 0xABCD8020, 0xFEDC0020, 0xFFFF0000];
        var bytes = Batch(false, words);
        var vertices = Ps2GeomVifVertexDecoder.ExtractVerticesFromVif(bytes, 0, bytes.Length,
            Vector3.Zero, out var starts);
        var draw = Prepare(vertices, starts);

        Assert.Equal(words.Select(static word => (uint?)word),
            draw.Vertices.ToArray().Select(static vertex => vertex.SourcePositionW));
        Assert.True(draw.Vertices.Span[0].IsStripRestart);
        Assert.True(draw.Vertices.Span[1].IsStripRestart);
        Assert.False(draw.Vertices.Span[2].IsStripRestart);
        Assert.False(draw.Vertices.Span[3].IsStripRestart);
        Assert.Equal(new[] { 0, 1, 2, 2, 1, 3 }, draw.Indices.ToArray());
    }

    [Fact]
    public void SyntheticBatchRestartDoesNotAlterSourceWOrJoinIndependentStripQueues()
    {
        var bytes = Batch(true, [0, 0x20, 0]).Concat(Batch(false, [0x20, 0, 0x20, 0])).ToArray();
        var vertices = Ps2GeomVifVertexDecoder.ExtractVerticesFromVif(bytes, 0, bytes.Length,
            Vector3.Zero, out var starts);
        var draw = Prepare(vertices, starts);

        Assert.Equal(new[] { 0, 3 }, draw.SourceBatchStarts.ToArray());
        Assert.True(draw.Vertices.Span[3].IsStripRestart); // Legacy compatibility batch fence.
        Assert.Equal(0x20u, draw.Vertices.Span[3].SourcePositionW); // No authored ADC bit.
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 5, 4, 6 }, draw.Indices.ToArray());
        Assert.Equal(0x20u, draw.Vertices.Span[5].SourcePositionW);
        Assert.Equal(0u, draw.Vertices.Span[6].SourcePositionW);

        // The per-MSCAL parser does not synthesize the combined-array fence either.
        var batches = Ps2GeomVifVertexDecoder.ExtractBatchesFromVif(bytes, 0, bytes.Length, Vector3.Zero);
        Assert.Equal(2, batches.Count);
        Assert.False(batches[1].Vertices[0].IsStripRestart);
        Assert.Equal(draw.Vertices.Span[3].SourcePositionW, batches[1].Vertices[0].SourcePositionW);
    }

    [Fact]
    public void PlacementPreservesLiteralSourceFlagsAndSyntheticVerticesRemainUnknown()
    {
        var bytes = Batch(true, [0x8000, 0x8020, 0x20]);
        var vertices = Ps2GeomVifVertexDecoder.ExtractVerticesFromVif(bytes, 0, bytes.Length, Vector3.Zero);
        var transform = Matrix4x4.CreateRotationY(0.7f) * Matrix4x4.CreateTranslation(4, 5, 6);
        var placed = Ps2MdlPlacementResolver.ApplyPlacement(vertices,
            new Ps2MdlPlacementResolver.BatchPlacement(0, 0, 0, transform));

        Assert.Equal(vertices.Select(static vertex => vertex.SourcePositionW),
            placed.Select(static vertex => vertex.SourcePositionW));
        Assert.Equal(Vector3.Transform(vertices[2].Position, transform), placed[2].Position);
        var synthetic = new Ps2Vertex(Vector3.Zero, Vector3.UnitY, 128, 128, 128, 128,
            0, 0, false, true, false, true);
        Assert.Null(synthetic.SourcePositionW);
        Assert.Null(Ps2MdlPlacementResolver.ApplyPlacement([synthetic],
            new Ps2MdlPlacementResolver.BatchPlacement(0, 0, 0, transform))[0].SourcePositionW);
    }

    [Fact]
    public void SingleSidedDispatchAloneDoesNotQualifyAnUnprovenTreeAsAStaticLevel()
    {
        var bytes = Batch(true, [0x8000, 0x8020, 0]);
        var vertices = Ps2GeomVifVertexDecoder.ExtractVerticesFromVif(bytes, 0, bytes.Length,
            Vector3.Zero, out var starts);
        var draw = Prepare(vertices, starts, new Ps2GeomGsContext
        {
            DrawDispatch = 0x3C,
            DrawSingleSided = true,
            DrawPrimTemplate = 0x7C
        });

        Assert.Equal(0x3C, draw.DrawDispatch);
        Assert.True(draw.State.DrawSingleSided);
        Assert.False(draw.IsStaticLevel);
        Assert.Null(Prepare(vertices, starts).DrawDispatch);
    }

    private static Ps2WorldzonePreparedDraw Prepare(Ps2Vertex[] vertices, int[] starts,
        Ps2GeomGsContext state = default)
    {
        var preparation = new Ps2WorldzoneNativePreparation(1, null, TestContext.Current.CancellationToken);
        preparation.Append(new Ps2GeomScene
        {
            Leaves = [new Ps2GeomLeaf { Vertices = vertices, SourceBatchStarts = starts, SourceGsContext = state }]
        }, "source", [], static _ => null, null, "world");
        return Assert.Single(preparation.Complete("test", WorldzoneTimeOfDay.Day).Draws);
    }

    private static byte[] Batch(bool shortPositions, uint[] words)
    {
        var stride = shortPositions ? 8 : 16;
        var bytes = new byte[12 + words.Length * stride];
        bytes[0] = 1;
        bytes[3] = 0x05; // STMOD(1).
        bytes[6] = checked((byte)words.Length);
        bytes[7] = shortPositions ? (byte)0x6D : (byte)0x6C; // V4_16 / V4_32.
        for (var vertex = 0; vertex < words.Length; vertex++)
        {
            var offset = 8 + vertex * stride;
            if (shortPositions)
            {
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(offset), checked((short)vertex));
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(offset + 2), checked((short)(vertex / 2)));
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset + 6), checked((ushort)words[vertex]));
            }
            else
            {
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), vertex);
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset + 4), vertex / 2);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset + 12), words[vertex]);
            }
        }
        bytes[^4] = 8;
        bytes[^1] = 0x14; // MSCAL(8).
        return bytes;
    }
}
