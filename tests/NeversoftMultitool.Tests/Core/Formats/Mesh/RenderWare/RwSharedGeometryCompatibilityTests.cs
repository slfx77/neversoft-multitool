using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

/// <summary>Preserves the application's geometry prefix salvage, version selection and target-zero morph behavior.</summary>
public sealed class RwSharedGeometryCompatibilityTests
{
    private const string UvReason = "DFF multiple UV sets or native geometry requires the compatibility viewer.";
    private const string ConsumptionReason = "The DFF geometry data consumption differs from its declared struct extent.";
    private const string IncompleteClumpReason = "Incomplete DFF source declarations retain the compatibility viewer.";
    private static readonly byte[] Colors = [11, 22, 33, 44, 55, 66, 77, 88, 99, 111, 123, 135];
    private static readonly float[] SurfaceValues = [101, 103, 107];
    private static readonly float[] FirstUvs = [0.125f, 0.25f, 0.5f, 0.75f, 1.25f, -0.5f];
    private static readonly float[] SecondUvs = [11, 12, 13, 14, 15, 16];
    private static readonly float[] FirstPositions = [1, 2, 3, 4, 5, 6, 7, 8, 9];
    private static readonly float[] LaterPositions = [91, 92, 93, 94, 95, 96, 97, 98, 99];
    private static readonly float[] FirstNormals = [0, 3, 4, -2, 0, 0, 0, 0, 0];
    private static readonly float[] LaterNormals = [11, 12, 13, 14, 15, 16, 17, 18, 19];

    /// <summary>Complete channels retain UV0, authored triangle order and target-zero data in independently owned arrays.</summary>
    [Fact]
    public void CompleteGeometryRetainsOwnedChannelsAndFirstMorph()
    {
        var body = Prefix(8, 2, 1, 3, 1, Colors, Floats(FirstUvs), Floats(SecondUvs), Triangle(), Morph());
        var bytes = Dff(body);
        var clump = RwDffFile.Parse(bytes);
        var geometry = Assert.Single(clump.Geometries);
        Array.Clear(bytes);

        Assert.Equal(8, geometry.Flags);
        Assert.Equal(1, geometry.SourceMorphTargetCount);
        Assert.NotNull(geometry.Colors);
        Assert.Collection(geometry.Colors,
            color => Assert.Equal(((byte)11, (byte)22, (byte)33, (byte)44), ColorValues(color)),
            color => Assert.Equal(((byte)55, (byte)66, (byte)77, (byte)88), ColorValues(color)),
            color => Assert.Equal(((byte)99, (byte)111, (byte)123, (byte)135), ColorValues(color)));
        AssertFirstUvs(geometry);
        Assert.Equal((2, 0, 1, 9), TriangleValues(Assert.Single(geometry.Triangles)));
        AssertFirstMorph(geometry);
        Assert.Equal(UvReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>The raw 0x0340 library word selects legacy surface values and TEXTURED alone controls its UV count.</summary>
    /// <param name="textured">Whether the legacy TEXTURED flag is present instead of TEXTURED2 alone.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LegacyRawVersionSkipsSurfaceValuesAndUsesOnlyTexturedFlag(bool textured)
    {
        var flags = (ushort)(textured ? 4 : 0x80);
        var body = Prefix(flags, 2, 1, 3, 1, Floats(SurfaceValues),
            textured ? Floats(FirstUvs) : [], Triangle(), Morph());
        var clump = RwDffFile.Parse(Dff(body, rawVersion: 0x0340));
        var geometry = Assert.Single(clump.Geometries);

        Assert.Equal((int)flags, geometry.Flags);
        if (textured)
        {
            AssertFirstUvs(geometry);
        }
        else
        {
            Assert.Null(geometry.UVs);
        }
        Assert.Null(geometry.Colors);
        Assert.Equal((2, 0, 1, 9), TriangleValues(Assert.Single(geometry.Triangles)));
        AssertFirstMorph(geometry);
        Assert.Equal(IncompleteClumpReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>Physical channels and morph data survive a STRUCT and geometry boundary inside the last UV record.</summary>
    [Fact]
    public void PhysicalBytesBeyondDeclaredStructRetainGeometryAndFirstDiagnostic()
    {
        var body = Prefix(4, 1, 1, 3, 1, Floats(FirstUvs), Triangle(), Morph());
        var clump = RwDffFile.Parse(Dff(body, declaredStructSize: 36, shortenGeometry: true));
        var geometry = Assert.Single(clump.Geometries);

        AssertFirstUvs(geometry);
        Assert.Equal((2, 0, 1, 9), TriangleValues(Assert.Single(geometry.Triangles)));
        AssertFirstMorph(geometry);
        Assert.Equal(ConsumptionReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>Only complete physical RGBA records populate a partially available color array.</summary>
    [Fact]
    public void IncompleteColorsRetainCompletePrefixAndDefaultSlots()
    {
        var clump = RwDffFile.Parse(Dff(Prefix(8, 0, 0, 3, 0, Colors.AsSpan(0, 6).ToArray())));
        var geometry = Assert.Single(clump.Geometries);

        Assert.NotNull(geometry.Colors);
        Assert.Collection(geometry.Colors,
            color => Assert.Equal(((byte)11, (byte)22, (byte)33, (byte)44), ColorValues(color)),
            color => Assert.Equal(default(RwVertexColor), color),
            color => Assert.Equal(default(RwVertexColor), color));
        Assert.Empty(geometry.Vertices);
        Assert.Empty(geometry.Triangles);
        Assert.Equal(ConsumptionReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>An incomplete UV pair leaves that vertex and following slots at their existing zero defaults.</summary>
    [Fact]
    public void IncompleteUvsRetainCompletePairAndDefaultSlots()
    {
        var body = Prefix(0, 1, 0, 3, 0, Floats(FirstUvs.AsSpan(0, 3)));
        var clump = RwDffFile.Parse(Dff(body));
        var geometry = Assert.Single(clump.Geometries);

        Assert.NotNull(geometry.UVs);
        Assert.Collection(geometry.UVs,
            uv => Assert.Equal(new Vector2(0.125f, 0.25f), uv),
            uv => Assert.Equal(Vector2.Zero, uv),
            uv => Assert.Equal(Vector2.Zero, uv));
        Assert.Null(geometry.Colors);
        Assert.Equal(ConsumptionReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>An incomplete triangle does not replace the successfully parsed first triangle or its remaining default slot.</summary>
    [Fact]
    public void IncompleteTrianglesRetainCompleteRecordAndDefaultSlot()
    {
        var clump = RwDffFile.Parse(Dff(Prefix(0, 0, 2, 3, 0, Triangle(), new byte[4])));
        var geometry = Assert.Single(clump.Geometries);

        Assert.Collection(geometry.Triangles,
            triangle => Assert.Equal((2, 0, 1, 9), TriangleValues(triangle)),
            triangle => Assert.Equal((0, 0, 0, 0), TriangleValues(triangle)));
        Assert.Equal(ConsumptionReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>The complete second UV set remains opaque even when its first bytes resemble a triangle and no triangle follows.</summary>
    [Fact]
    public void AdditionalUvSetAdvancesCursorBeforeIncompleteTriangle()
    {
        var body = Prefix(0, 2, 1, 3, 1, Floats(FirstUvs), Triangle(), new byte[16]);
        var clump = RwDffFile.Parse(Dff(body));
        var geometry = Assert.Single(clump.Geometries);

        AssertFirstUvs(geometry);
        Assert.Equal((0, 0, 0, 0), TriangleValues(Assert.Single(geometry.Triangles)));
        Assert.Empty(geometry.Vertices);
        Assert.Null(geometry.Normals);
        Assert.Equal(Vector4.Zero, geometry.BoundingSphere);
        Assert.Equal(UvReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>The entire upper sixteen-bit field remains the modern UV count, including the native marker bit.</summary>
    [Fact]
    public void ModernUvCountRetainsFullUpperWordDuringIncompleteSalvage()
    {
        var body = Prefix(0, 0x0101, 1, 1, 1, Floats(FirstUvs.AsSpan(0, 2)), Triangle(),
            Morph(vertexCount: 1, normalPresence: 0));
        var clump = RwDffFile.Parse(Dff(body));
        var geometry = Assert.Single(clump.Geometries);

        Assert.NotNull(geometry.UVs);
        Assert.Equal(new Vector2(0.125f, 0.25f), Assert.Single(geometry.UVs));
        Assert.Equal((0, 0, 0, 0), TriangleValues(Assert.Single(geometry.Triangles)));
        Assert.Empty(geometry.Vertices);
        Assert.Equal(Vector4.Zero, geometry.BoundingSphere);
        Assert.Equal(1, geometry.SourceMorphTargetCount);
        Assert.Equal(UvReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>Later targets cannot supply absent target-zero arrays or replace present ones; nonzero presence words remain true.</summary>
    /// <param name="firstHasArrays">Whether the first morph declares positions and normals.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LaterMorphsPreserveFirstTargetPresenceAndData(bool firstHasArrays)
    {
        var first = Morph(vertexPresence: firstHasArrays ? -7 : 0, normalPresence: firstHasArrays ? 2 : 0);
        var body = Prefix(0, 0, 0, 3, 2, first, Morph(later: true));
        var clump = RwDffFile.Parse(Dff(body));
        var geometry = Assert.Single(clump.Geometries);

        Assert.Equal(2, geometry.SourceMorphTargetCount);
        Assert.Equal(new Vector4(31, 37, 41, 43), geometry.BoundingSphere);
        if (firstHasArrays)
        {
            AssertFirstMorph(geometry);
        }
        else
        {
            Assert.Empty(geometry.Vertices);
            Assert.Null(geometry.Normals);
        }
        Assert.Equal(IncompleteClumpReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>A partial final float in target zero still throws instead of publishing a salvaged target.</summary>
    /// <param name="truncateNormals">Whether the missing byte belongs to normals after a complete position array.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FirstMorphPartialFloatRetainsOriginalArgumentException(bool truncateNormals)
    {
        var morph = Morph(vertexPresence: -7, normalPresence: truncateNormals ? int.MinValue : 0);
        var bytes = Dff(Prefix(0, 0, 0, 3, 1, morph[..^1]));

        Assert.Throws<ArgumentException>(() => RwDffFile.Parse(bytes));
    }

    /// <summary>A present target-zero channel with no physical first float retains its original index exception.</summary>
    [Fact]
    public void FirstMorphMissingArrayRetainsOriginalIndexException()
    {
        var bytes = Dff(Prefix(0, 0, 0, 3, 1, Morph(normalPresence: 0)[..24]));

        var failure = Assert.Throws<ArgumentOutOfRangeException>(() => RwDffFile.Parse(bytes));

        Assert.Equal("startIndex", failure.ParamName);
    }

    /// <summary>A short first header remains unobserved and cannot supply even its physically complete sphere.</summary>
    [Fact]
    public void ShortFirstMorphHeaderRetainsEmptyTargetAndConsumptionDiagnostic()
    {
        var clump = RwDffFile.Parse(Dff(Prefix(0, 0, 0, 3, 1, Morph()[..23])));
        var geometry = Assert.Single(clump.Geometries);

        Assert.Equal(1, geometry.SourceMorphTargetCount);
        Assert.Empty(geometry.Vertices);
        Assert.Null(geometry.Normals);
        Assert.Equal(Vector4.Zero, geometry.BoundingSphere);
        Assert.Equal(ConsumptionReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>A complete later header skips both declared arrays even when neither has physical storage.</summary>
    [Fact]
    public void MissingLaterMorphArraysRetainFirstTargetAndUncheckedConsumption()
    {
        var later = Morph(later: true, vertexPresence: -3, normalPresence: int.MinValue);
        var clump = RwDffFile.Parse(Dff(Prefix(0, 0, 0, 3, 2, Morph(), later[..24])));
        var geometry = Assert.Single(clump.Geometries);

        Assert.Equal(2, geometry.SourceMorphTargetCount);
        AssertFirstMorph(geometry);
        Assert.Equal(ConsumptionReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>Complete later targets advance by their own channel flags without replacing target-zero data.</summary>
    [Fact]
    public void ThreeMorphsConsumeDistinctChannelLayoutsInSourceOrder()
    {
        var body = Prefix(0, 0, 0, 3, 3, Morph(),
            Morph(later: true, vertexPresence: -11, normalPresence: 0),
            Morph(later: true, vertexPresence: 0, normalPresence: int.MinValue));
        var clump = RwDffFile.Parse(Dff(body));
        var geometry = Assert.Single(clump.Geometries);

        Assert.Equal(3, geometry.SourceMorphTargetCount);
        AssertFirstMorph(geometry);
        Assert.Equal(IncompleteClumpReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>A negative raw normal-presence word selects unchanged normals without inventing positions.</summary>
    [Fact]
    public void FirstMorphNormalsOnlyPreservesSignedPresenceAndUnnormalizedValues()
    {
        var clump = RwDffFile.Parse(Dff(Prefix(0, 0, 0, 3, 1,
            Morph(vertexPresence: 0, normalPresence: int.MinValue))));
        var geometry = Assert.Single(clump.Geometries);

        Assert.Empty(geometry.Vertices);
        Assert.NotNull(geometry.Normals);
        Assert.Collection(geometry.Normals,
            normal => Assert.Equal(new Vector3(0, 3, 4), normal),
            normal => Assert.Equal(new Vector3(-2, 0, 0), normal),
            normal => Assert.Equal(Vector3.Zero, normal));
        Assert.Equal(new Vector4(31, 37, 41, 43), geometry.BoundingSphere);
        Assert.Equal(IncompleteClumpReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>An overflowing later-target skip preserves the original next-header exception without allocating its arrays.</summary>
    [Fact]
    public void WrappedLaterMorphCursorRetainsOriginalIndexException()
    {
        const int vertices = 178_956_970;
        var first = Morph(vertexPresence: 0, normalPresence: 0);
        var laterHeader = Morph(later: true, normalPresence: 0)[..24];
        var bytes = Dff(Prefix(0, 0, 0, vertices, 3, first, laterHeader));

        var failure = Assert.Throws<ArgumentOutOfRangeException>(() => RwDffFile.Parse(bytes));

        Assert.Equal("startIndex", failure.ParamName);
    }

    /// <summary>Checks the retained first UV set against three independent literal pairs.</summary>
    /// <param name="geometry">The public application geometry.</param>
    private static void AssertFirstUvs(RwGeometry geometry)
    {
        Assert.NotNull(geometry.UVs);
        Assert.Collection(geometry.UVs,
            uv => Assert.Equal(new Vector2(0.125f, 0.25f), uv),
            uv => Assert.Equal(new Vector2(0.5f, 0.75f), uv),
            uv => Assert.Equal(new Vector2(1.25f, -0.5f), uv));
    }

    /// <summary>Checks first-target positions, unchanged normals and the original bounding sphere.</summary>
    /// <param name="geometry">The public application geometry.</param>
    private static void AssertFirstMorph(RwGeometry geometry)
    {
        Assert.Collection(geometry.Vertices,
            vertex => Assert.Equal(new Vector3(1, 2, 3), vertex),
            vertex => Assert.Equal(new Vector3(4, 5, 6), vertex),
            vertex => Assert.Equal(new Vector3(7, 8, 9), vertex));
        Assert.NotNull(geometry.Normals);
        Assert.Collection(geometry.Normals,
            normal => Assert.Equal(new Vector3(0, 3, 4), normal),
            normal => Assert.Equal(new Vector3(-2, 0, 0), normal),
            normal => Assert.Equal(Vector3.Zero, normal));
        Assert.Equal(new Vector4(31, 37, 41, 43), geometry.BoundingSphere);
    }

    /// <summary>Encodes an independently declared geometry header followed by literal channel and morph fragments.</summary>
    /// <param name="flags">The low sixteen source flags.</param>
    /// <param name="uvField">The complete upper sixteen-bit field.</param>
    /// <param name="triangles">The declared triangle count.</param>
    /// <param name="vertices">The declared vertex count.</param>
    /// <param name="morphs">The declared morph-target count.</param>
    /// <param name="parts">The exact ordered physical bytes after the header.</param>
    /// <returns>A geometry STRUCT body, including any intentionally incomplete arrays.</returns>
    private static byte[] Prefix(ushort flags, ushort uvField, int triangles, int vertices, int morphs,
        params byte[][] parts)
    {
        var header = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(header, flags);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), uvField);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), triangles);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), vertices);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), morphs);
        return Combine(header, Combine(parts));
    }

    /// <summary>Authors a morph with distinct sphere and array values, preserving arbitrary nonzero presence words.</summary>
    /// <param name="later">Whether to use deliberately different data for a later target.</param>
    /// <param name="vertexPresence">The raw signed position-presence word.</param>
    /// <param name="normalPresence">The raw signed normal-presence word.</param>
    /// <param name="vertexCount">The small authored vertex count, either one or three.</param>
    /// <returns>A complete morph header and its explicitly present arrays.</returns>
    private static byte[] Morph(bool later = false, int vertexPresence = 1, int normalPresence = 1, int vertexCount = 3)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(later ? 131f : 31f);
        writer.Write(later ? 137f : 37f);
        writer.Write(later ? 141f : 41f);
        writer.Write(later ? 143f : 43f);
        writer.Write(vertexPresence);
        writer.Write(normalPresence);
        if (vertexPresence != 0)
        {
            writer.Write(Floats((later ? LaterPositions : FirstPositions).AsSpan(0, vertexCount * 3)));
        }
        if (normalPresence != 0)
        {
            writer.Write(Floats((later ? LaterNormals : FirstNormals).AsSpan(0, vertexCount * 3)));
        }
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>Encodes the distinct DFF words V1, V0, material, V2 without deriving them from parsed output.</summary>
    /// <returns>One authored eight-byte triangle.</returns>
    private static byte[] Triangle()
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), 9);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), 1);
        return bytes;
    }

    /// <summary>Wraps one geometry in count-only containers, leaving unrelated frames, atomics and materials absent.</summary>
    /// <param name="body">The physical geometry STRUCT body.</param>
    /// <param name="rawVersion">The raw CLUMP library word used by the application's legacy comparison.</param>
    /// <param name="declaredStructSize">An optional shorter STRUCT declaration for physical-byte salvage.</param>
    /// <param name="shortenGeometry">Whether the geometry's parent boundary ends with the shortened STRUCT.</param>
    /// <returns>A complete physical DFF file with separately controlled nested extents.</returns>
    private static byte[] Dff(byte[] body, uint rawVersion = 0x34000, int? declaredStructSize = null,
        bool shortenGeometry = false)
    {
        var structure = Chunk(1, body);
        if (declaredStructSize is { } size)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(structure.AsSpan(4), (uint)size);
        }
        var geometry = Chunk(0x0F, structure);
        if (shortenGeometry)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(geometry.AsSpan(4), (uint)(12 + declaredStructSize!.Value));
        }
        var count = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(count, 1);
        var bytes = Chunk(0x10, Chunk(1, new byte[4]), Chunk(0x1A, Chunk(1, count), geometry));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), rawVersion);
        return bytes;
    }

    /// <summary>Encodes exact little-endian float components independently of any production decoder.</summary>
    /// <param name="values">The authored component sequence.</param>
    /// <returns>The exact stored float words.</returns>
    private static byte[] Floats(ReadOnlySpan<float> values)
    {
        var bytes = new byte[values.Length * 4];
        for (var index = 0; index < values.Length; index++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(index * 4), values[index]);
        }
        return bytes;
    }

    /// <summary>Creates a physically complete RenderWare chunk with an intentionally independent child library word.</summary>
    /// <param name="type">The literal chunk type.</param>
    /// <param name="parts">The exact ordered physical payload fragments.</param>
    /// <returns>A chunk header followed by all payload bytes.</returns>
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

    /// <summary>Concatenates fixture fragments without interpreting their contents or declarations.</summary>
    /// <param name="parts">The exact source-order arrays.</param>
    /// <returns>All supplied bytes in a newly owned buffer.</returns>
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

    /// <summary>Projects the public triangle fields into independently assertable named-order values.</summary>
    /// <param name="triangle">The parsed application triangle.</param>
    /// <returns>The V0, V1, V2 and material fields.</returns>
    private static (int, int, int, int) TriangleValues(RwTriangle triangle) =>
        (triangle.V0, triangle.V1, triangle.V2, triangle.MaterialIndex);

    /// <summary>Projects the public color channels without relying on packed-word implementation details.</summary>
    /// <param name="color">The parsed application vertex color.</param>
    /// <returns>The stored R, G, B and A components.</returns>
    private static (byte, byte, byte, byte) ColorValues(RwVertexColor color) =>
        (color.R, color.G, color.B, color.A);
}
