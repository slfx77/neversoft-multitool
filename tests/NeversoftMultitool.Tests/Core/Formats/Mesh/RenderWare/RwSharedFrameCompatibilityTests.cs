using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

/// <summary>Preserves public DFF frame values, physical-buffer salvage and native-preview diagnostics.</summary>
public sealed class RwSharedFrameCompatibilityTests
{
    private const int FirstFlags = unchecked((int)0x89ABCDEF);
    private const string ConsumptionReason = "The DFF frame data consumption differs from its declared struct extent.";
    private const string IncompleteClumpReason = "Incomplete DFF source declarations retain the compatibility viewer.";
    private static readonly float[] FrameComponents = [2, 3, 5, 7, 11, 13, 17, 19, 23, 29, 31, 37];

    /// <summary>Rows remain basis vectors, translation occupies the last row, and signed source metadata is retained.</summary>
    [Fact]
    public void FramesRetainMatrixOrientationParentAndSignedFlags()
    {
        var bytes = Clump(FrameList(2, Combine(Record(-1, FirstFlags), Record(0, int.MinValue))));
        var clump = RwDffFile.Parse(bytes);
        Array.Clear(bytes);

        Assert.Collection(clump.Frames,
            frame =>
            {
                AssertFirstFrame(frame);
                Assert.Equal(new Vector3(96, 113, 137), Vector3.Transform(new Vector3(1, 2, 3), frame.LocalTransform));
                Assert.Equal(new Vector4(0, 0, 0, 1),
                    new Vector4(frame.LocalTransform.M14, frame.LocalTransform.M24,
                        frame.LocalTransform.M34, frame.LocalTransform.M44));
            },
            frame =>
            {
                Assert.Equal(0, frame.ParentIndex);
                Assert.Equal(int.MinValue, frame.Flags);
                Assert.Equal(new Vector3(29, 31, 37), Vector3.Transform(Vector3.Zero, frame.LocalTransform));
            });
        Assert.Equal(IncompleteClumpReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>A complete physical frame survives a STRUCT declaration ending before its flags, with native refusal.</summary>
    [Fact]
    public void ShortDeclaredStructRetainsPhysicallyCompleteFrame()
    {
        var clump = RwDffFile.Parse(Clump(FrameList(1, Record(-1, FirstFlags), declaredStructSize: 56)));

        AssertFirstFrame(Assert.Single(clump.Frames));
        Assert.Equal(ConsumptionReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>Physical truncation retains a complete prefix and the original array's unfilled reference slot.</summary>
    /// <param name="secondRecordBytes">The physical prefix length of the incomplete second record.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    [InlineData(55)]
    public void IncompleteSecondFrameRetainsPrefixAndDefaultRemainingSlot(int secondRecordBytes)
    {
        var partial = Record(0, int.MinValue).AsSpan(0, secondRecordBytes).ToArray();
        var clump = RwDffFile.Parse(Clump(FrameList(2, Combine(Record(-1, FirstFlags), partial))));

        Assert.Collection(clump.Frames, AssertFirstFrame, frame => Assert.Null(frame));
        Assert.Equal("Incomplete DFF frame data retains the compatibility viewer.", clump.NativePreviewUnsupportedReason);
    }

    /// <summary>An overdeclared frame STRUCT retains the physical record and reports the header before its consumption mismatch.</summary>
    [Fact]
    public void OverdeclaredStructRetainsFrameAndHeaderDiagnosticPrecedence()
    {
        var clump = RwDffFile.Parse(Clump(FrameList(1, Record(-1, FirstFlags), declaredStructSize: 64)));

        AssertFirstFrame(Assert.Single(clump.Frames));
        Assert.Equal("An out-of-range DFF frame header retains the compatibility viewer.", clump.NativePreviewUnsupportedReason);
    }

    /// <summary>Opaque STRUCT suffix bytes cause a consumption refusal before the following unsupported extension is considered.</summary>
    [Fact]
    public void StructConsumptionMismatchPrecedesExtensionDiagnostic()
    {
        var recordWithSuffix = Combine(Record(-1, FirstFlags), new byte[4]);
        var clump = RwDffFile.Parse(Clump(FrameList(1, recordWithSuffix, null, Chunk(3, Chunk(0x12345678)))));

        AssertFirstFrame(Assert.Single(clump.Frames));
        Assert.Equal(ConsumptionReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>Exact frame extents expose unsupported plugin or child diagnostics without changing the frame data.</summary>
    /// <param name="childType">The type occupying the frame's extension slot.</param>
    /// <param name="expectedReason">The existing application diagnostic for that child.</param>
    [Theory]
    [InlineData(3u, "DFF plugin 0x12345678 in chunk 0x000E requires the compatibility viewer.")]
    [InlineData(0x7777u, "DFF frame chunk 0x00007777 requires the compatibility viewer.")]
    public void ExactStructExtentPreservesExtensionAndChildDiagnostics(uint childType, string expectedReason)
    {
        var clump = RwDffFile.Parse(Clump(FrameList(1, Record(-1, FirstFlags), null,
            Chunk(childType, Chunk(0x12345678)))));

        AssertFirstFrame(Assert.Single(clump.Frames));
        Assert.Equal(expectedReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>Frame names and complete HAnim metadata remain observed; a short HAnim declaration retains its plugin refusal.</summary>
    /// <param name="pluginType">The authored metadata plugin identifier.</param>
    /// <param name="pluginSize">The exact plugin payload size.</param>
    /// <param name="expectedReason">The diagnostic remaining after the frame extension is observed.</param>
    [Theory]
    [InlineData(0x0253F2FEu, 5, IncompleteClumpReason)]
    [InlineData(0x011Eu, 12, IncompleteClumpReason)]
    [InlineData(0x011Eu, 11, "DFF plugin 0x0000011E in chunk 0x000E requires the compatibility viewer.")]
    public void FrameMetadataAdmissionRetainsExistingSizeRule(uint pluginType, int pluginSize, string expectedReason)
    {
        var clump = RwDffFile.Parse(Clump(FrameList(1, Record(-1, FirstFlags), null,
            Chunk(3, Chunk(pluginType, new byte[pluginSize])))));

        AssertFirstFrame(Assert.Single(clump.Frames));
        Assert.Equal(expectedReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>Only one extension slot per declared frame is observed, leaving a second child's plugin unexamined.</summary>
    [Fact]
    public void ExcessFrameExtensionsRetainUnobservedDeclarationDiagnostic()
    {
        var clump = RwDffFile.Parse(Clump(FrameList(1, Record(-1, FirstFlags), null,
            Chunk(3), Chunk(3, Chunk(0x12345678)))));

        AssertFirstFrame(Assert.Single(clump.Frames));
        Assert.Equal("Unobserved DFF frame declarations retain the compatibility viewer.", clump.NativePreviewUnsupportedReason);
    }

    /// <summary>An unavailable extension payload reports its physical truncation before the frame-level extent diagnostic.</summary>
    [Fact]
    public void IncompleteExtensionDiagnosticPrecedesOutOfRangeFrameExtension()
    {
        var extension = Chunk(3);
        BinaryPrimitives.WriteUInt32LittleEndian(extension.AsSpan(4), 8);
        var clump = RwDffFile.Parse(Clump(FrameList(1, Record(-1, FirstFlags), null, extension)));

        AssertFirstFrame(Assert.Single(clump.Frames));
        Assert.Equal("An incomplete DFF extension retains the compatibility viewer.", clump.NativePreviewUnsupportedReason);
    }

    /// <summary>A diagnostic from an earlier clump child remains authoritative when the frame declaration is also unsupported.</summary>
    [Fact]
    public void EarlierClumpDiagnosticPrecedesFrameConsumptionMismatch()
    {
        var clump = RwDffFile.Parse(Clump(Chunk(0x4321),
            FrameList(1, Record(-1, FirstFlags), declaredStructSize: 56)));

        AssertFirstFrame(Assert.Single(clump.Frames));
        Assert.Equal("DFF clump chunk 0x00004321 requires the compatibility viewer.", clump.NativePreviewUnsupportedReason);
    }

    /// <summary>Unsupported counts return the existing empty frame collection without allocating count-sized arrays.</summary>
    /// <param name="count">A nonpositive count or the first count above the application's limit.</param>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(10001)]
    public void UnsupportedFrameCountsRetainEmptyCollectionAndDiagnostic(int count)
    {
        var clump = RwDffFile.Parse(Clump(FrameList(count, [])));

        Assert.Empty(clump.Frames);
        Assert.Equal("An unsupported DFF frame count retains the compatibility viewer.", clump.NativePreviewUnsupportedReason);
    }

    /// <summary>Checks one independently authored record using its source basis vectors and signed metadata.</summary>
    /// <param name="frame">The public frame returned by DFF parsing.</param>
    private static void AssertFirstFrame(RwFrame frame)
    {
        Assert.NotNull(frame);
        Assert.Equal(-1, frame.ParentIndex);
        Assert.Equal(FirstFlags, frame.Flags);
        Assert.Equal(new Vector3(2, 3, 5), Vector3.TransformNormal(Vector3.UnitX, frame.LocalTransform));
        Assert.Equal(new Vector3(7, 11, 13), Vector3.TransformNormal(Vector3.UnitY, frame.LocalTransform));
        Assert.Equal(new Vector3(17, 19, 23), Vector3.TransformNormal(Vector3.UnitZ, frame.LocalTransform));
        Assert.Equal(new Vector3(29, 31, 37), Vector3.Transform(Vector3.Zero, frame.LocalTransform));
    }

    /// <summary>Encodes literal nonsymmetric basis and translation values followed by signed frame metadata.</summary>
    /// <param name="parent">The stored parent frame index.</param>
    /// <param name="flags">The raw signed flags word.</param>
    /// <returns>One complete 56-byte frame record.</returns>
    private static byte[] Record(int parent, int flags)
    {
        var bytes = new byte[56];
        for (var index = 0; index < FrameComponents.Length; index++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(index * 4), FrameComponents[index]);
        }
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(48), parent);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(52), flags);
        return bytes;
    }

    /// <summary>Builds a frame list with separately controllable physical bytes and declared STRUCT length.</summary>
    /// <param name="count">The stored frame count.</param>
    /// <param name="records">The physical record bytes, including intentional prefixes or suffixes.</param>
    /// <param name="declaredStructSize">An optional replacement length for malformed extent cases.</param>
    /// <param name="children">The exact chunks following the physical STRUCT bytes.</param>
    /// <returns>The complete enclosing frame-list chunk.</returns>
    private static byte[] FrameList(int count, byte[] records, uint? declaredStructSize = null, params byte[][] children)
    {
        var countBytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(countBytes, count);
        var structure = Chunk(1, countBytes, records);
        if (declaredStructSize is { } size)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(structure.AsSpan(4), size);
        }
        return Chunk(0x0E, structure, Combine(children));
    }

    /// <summary>Wraps frame-focused children in a CLUMP declaring no atomics, so unrelated parsing is unnecessary.</summary>
    /// <param name="children">The exact direct children after the clump's count STRUCT.</param>
    /// <returns>A complete DFF source whose missing geometry naturally retains the compatibility viewer.</returns>
    private static byte[] Clump(params byte[][] children) => Chunk(0x10, Chunk(1, new byte[4]), Combine(children));

    /// <summary>Independently encodes a chunk header and its complete physical payload.</summary>
    /// <param name="type">The literal chunk identifier.</param>
    /// <param name="parts">The source-ordered payload arrays.</param>
    /// <returns>The header and concatenated payload with matching declarations.</returns>
    private static byte[] Chunk(uint type, params byte[][] parts)
    {
        var payload = Combine(parts);
        var bytes = new byte[12 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, type);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 0x0310);
        payload.CopyTo(bytes, 12);
        return bytes;
    }

    /// <summary>Concatenates authored fixture fragments without consulting parser results.</summary>
    /// <param name="parts">The exact source-ordered byte arrays.</param>
    /// <returns>A new array containing every supplied fragment.</returns>
    private static byte[] Combine(params byte[][] parts)
    {
        var bytes = new byte[parts.Sum(part => part.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(bytes, offset);
            offset += part.Length;
        }
        return bytes;
    }
}
