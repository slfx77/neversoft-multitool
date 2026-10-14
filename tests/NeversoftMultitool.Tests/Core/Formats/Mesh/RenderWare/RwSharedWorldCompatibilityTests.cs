using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

/// <summary>Preserves the application's legacy WORLD traversal and owned geometry around Shared's borrowed readers.</summary>
public sealed class RwSharedWorldCompatibilityTests
{
    private const int RichWorldFlags = 0x98;
    private static readonly byte[] PackedNormals = [3, 4, 0, 0xA5, 0, 0, 0, 0xBB, 0x81, 0, 0, 0x55];
    private static readonly byte[] VertexColors = [11, 22, 33, 44, 55, 66, 77, 88, 99, 111, 123, 135];

    /// <summary>An unknown first child consumes a plane slot, so a third atomic child is not recovered.</summary>
    [Fact]
    public void PlaneUnknownChildConsumesSlotAndThirdChildIsIgnored()
    {
        var world = RwBspFile.Parse(World(0,
            Plane(24, Chunk(0x7777), Atomic(17), Atomic(29))));

        Assert.Equal(17, Assert.Single(world.Sections).MatListWindowBase);
    }

    /// <summary>Only the bounded declaration controls where plane children start; plane field values remain ignored.</summary>
    /// <param name="structLength">The exact number of opaque bytes declared by the plane's STRUCT.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(24)]
    [InlineData(31)]
    public void PlaneStructLengthAndFieldsDoNotControlTraversal(int structLength)
    {
        var world = RwBspFile.Parse(World(0, Plane(structLength, Atomic(11), Atomic(23))));

        Assert.Collection(world.Sections,
            section => Assert.Equal(11, section.MatListWindowBase),
            section => Assert.Equal(23, section.MatListWindowBase));
    }

    /// <summary>A broken second child retains the nested prefix and does not discard its parent's right-hand leaf.</summary>
    [Fact]
    public void MalformedNestedPlaneRetainsPrefixAndParentRightAtomic()
    {
        var nested = Plane(24, Atomic(11), IncompleteAtomicChunk());
        var world = RwBspFile.Parse(World(0, Plane(24, nested, Atomic(23))));

        Assert.Collection(world.Sections,
            section => Assert.Equal(11, section.MatListWindowBase),
            section => Assert.Equal(23, section.MatListWindowBase));
    }

    /// <summary>The collision extension begins after the whole declared STRUCT, including its opaque suffix.</summary>
    /// <param name="suffixLength">Opaque bytes between the known geometry arrays and the following extension.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(17)]
    public void CollisionExtensionStartsAtDeclaredStructEnd(int suffixLength)
    {
        var world = RwBspFile.Parse(World(RichWorldFlags, RichAtomic(suffixLength, includeCollision: true)));

        var section = Assert.Single(world.Sections);
        Assert.Equal((ushort)0x04C0, Assert.Single(section.TriangleCollisionFlags));
        Assert.Equal((2, 0, 1, 9), TriangleValues(Assert.Single(section.Triangles)));
    }

    /// <summary>Packed normals are normalized, their fourth byte is ignored, and a zero vector falls back to UnitY.</summary>
    [Fact]
    public void PackedNormalsRetainNormalizationAndZeroFallback()
    {
        var section = Assert.Single(RwBspFile.Parse(World(RichWorldFlags, RichAtomic())).Sections);

        Assert.NotNull(section.Normals);
        Assert.Collection(section.Normals,
            normal => Assert.InRange(Vector3.Distance(new Vector3(0.6f, 0.8f, 0), normal), 0, 0.000001f),
            normal => Assert.Equal(Vector3.UnitY, normal),
            normal => Assert.Equal(-Vector3.UnitX, normal));
    }

    /// <summary>TEXTURED2 alone retains UV0, skips UV1, and preserves material-first triangle words and the material base.</summary>
    [Fact]
    public void TwoUvSetsRetainUvZeroAndTriangleMaterialLayout()
    {
        var section = Assert.Single(RwBspFile.Parse(World(RichWorldFlags, RichAtomic())).Sections);

        Assert.Equal(37, section.MatListWindowBase);
        Assert.NotNull(section.UVs);
        Assert.Collection(section.UVs,
            uv => Assert.Equal(new Vector2(0.125f, 0.25f), uv),
            uv => Assert.Equal(new Vector2(0.5f, 0.75f), uv),
            uv => Assert.Equal(new Vector2(1.25f, -0.5f), uv));
        Assert.Equal((2, 0, 1, 9), TriangleValues(Assert.Single(section.Triangles)));
    }

    /// <summary>All published geometry and collision arrays remain independent of the mutable source buffer.</summary>
    [Fact]
    public void PublishedSectionOwnsItsArraysAfterSourceMutation()
    {
        var bytes = World(RichWorldFlags, RichAtomic(5, includeCollision: true));
        var section = Assert.Single(RwBspFile.Parse(bytes).Sections);
        Array.Clear(bytes);

        Assert.Collection(section.Vertices,
            vertex => Assert.Equal(new Vector3(1, 2, 3), vertex),
            vertex => Assert.Equal(new Vector3(4, 5, 6), vertex),
            vertex => Assert.Equal(new Vector3(7, 8, 9), vertex));
        Assert.NotNull(section.Normals);
        Assert.Equal(-Vector3.UnitX, section.Normals[2]);
        Assert.NotNull(section.Colors);
        Assert.Collection(section.Colors,
            color => Assert.Equal(((byte)11, (byte)22, (byte)33, (byte)44), ColorValues(color)),
            color => Assert.Equal(((byte)55, (byte)66, (byte)77, (byte)88), ColorValues(color)),
            color => Assert.Equal(((byte)99, (byte)111, (byte)123, (byte)135), ColorValues(color)));
        Assert.NotNull(section.UVs);
        Assert.Equal(new Vector2(1.25f, -0.5f), section.UVs[2]);
        Assert.Equal((2, 0, 1, 9), TriangleValues(Assert.Single(section.Triangles)));
        Assert.Equal((ushort)0x04C0, Assert.Single(section.TriangleCollisionFlags));
    }

    /// <summary>Creates a legacy WORLD whose declared totals deliberately differ from the small authored leaves.</summary>
    /// <param name="flags">The world's explicit attribute declaration.</param>
    /// <param name="children">The direct child chunks, already encoded in source order.</param>
    /// <returns>A complete WORLD chunk containing a 52-byte STRUCT and its supplied children.</returns>
    private static byte[] World(int flags, params byte[][] children)
    {
        var structure = new byte[52];
        BinaryPrimitives.WriteInt32LittleEndian(structure.AsSpan(28), 123);
        BinaryPrimitives.WriteInt32LittleEndian(structure.AsSpan(32), 456);
        BinaryPrimitives.WriteInt32LittleEndian(structure.AsSpan(48), flags);
        return Chunk(0x0B, Chunk(1, structure), Combine(children));
    }

    /// <summary>Encodes a plane with opaque STRUCT bytes and an explicitly ordered list of child chunks.</summary>
    /// <param name="structLength">The declared STRUCT size, including intentionally nonstandard lengths.</param>
    /// <param name="children">The immediate children, including any intentionally ignored third child.</param>
    /// <returns>The complete plane chunk.</returns>
    private static byte[] Plane(int structLength, params byte[][] children)
    {
        var structure = new byte[structLength];
        structure.AsSpan().Fill(0xA5);
        return Chunk(0x0A, Chunk(1, structure), Combine(children));
    }

    /// <summary>Creates a complete untextured three-vertex atomic sector used to identify traversal order.</summary>
    /// <param name="materialBase">A distinct application-visible marker for this leaf.</param>
    /// <returns>An atomic chunk with one complete geometry STRUCT.</returns>
    private static byte[] Atomic(int materialBase)
    {
        var structure = AtomicStructure(materialBase, 88);
        WriteTriangle(structure, 80);
        return Chunk(9, Chunk(1, structure));
    }

    /// <summary>Creates a literal three-vertex fixture carrying normals, colors, two UV sets and one triangle.</summary>
    /// <param name="suffixLength">Opaque bytes appended after the known geometry layout.</param>
    /// <param name="includeCollision">Whether a separate version-6 collision extension follows the STRUCT.</param>
    /// <returns>The complete atomic chunk, including its optional extension.</returns>
    private static byte[] RichAtomic(int suffixLength = 0, bool includeCollision = false)
    {
        var structure = AtomicStructure(37, 160 + suffixLength);
        PackedNormals.CopyTo(structure, 80);
        VertexColors.CopyTo(structure, 92);
        WriteVector2(structure, 104, 0.125f, 0.25f);
        WriteVector2(structure, 112, 0.5f, 0.75f);
        WriteVector2(structure, 120, 1.25f, -0.5f);
        WriteVector2(structure, 128, 13, 17);
        WriteVector2(structure, 136, 19, 23);
        WriteVector2(structure, 144, 29, 31);
        WriteTriangle(structure, 152);
        structure.AsSpan(160).Fill(0xE7);
        if (!includeCollision)
        {
            return Chunk(9, Chunk(1, structure));
        }

        var collision = new byte[6];
        BinaryPrimitives.WriteUInt32LittleEndian(collision, 6);
        BinaryPrimitives.WriteUInt16LittleEndian(collision.AsSpan(4), 0x04C0);
        return Chunk(9, Chunk(1, structure), Chunk(3, Chunk(0x0294AF01, collision)));
    }

    /// <summary>Writes fixed sector header and position values without using a production layout calculator.</summary>
    /// <param name="materialBase">The retained material-window base.</param>
    /// <param name="length">The exact authored STRUCT byte count.</param>
    /// <returns>The initialized STRUCT storage, ready for fixture-specific attributes.</returns>
    private static byte[] AtomicStructure(int materialBase, int length)
    {
        var structure = new byte[length];
        BinaryPrimitives.WriteInt32LittleEndian(structure, materialBase);
        BinaryPrimitives.WriteInt32LittleEndian(structure.AsSpan(4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(structure.AsSpan(8), 3);
        WriteVector3(structure, 12, -11, -22, -33);
        WriteVector3(structure, 24, 44, 55, 66);
        BinaryPrimitives.WriteUInt32LittleEndian(structure.AsSpan(36), 0x12345678);
        BinaryPrimitives.WriteUInt32LittleEndian(structure.AsSpan(40), 0x9ABCDEF0);
        WriteVector3(structure, 44, 1, 2, 3);
        WriteVector3(structure, 56, 4, 5, 6);
        WriteVector3(structure, 68, 7, 8, 9);
        return structure;
    }

    /// <summary>Declares an unavailable atomic body while keeping its header physically complete.</summary>
    /// <returns>A header declaring 4,096 absent payload bytes.</returns>
    private static byte[] IncompleteAtomicChunk()
    {
        var header = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(header, 9);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 4096);
        return header;
    }

    /// <summary>Writes distinct material-first triangle words, avoiding an all-zero ordering oracle.</summary>
    /// <param name="data">The fixture's writable STRUCT storage.</param>
    /// <param name="offset">The explicitly chosen triangle offset.</param>
    private static void WriteTriangle(Span<byte> data, int offset)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(data[offset..], 9);
        BinaryPrimitives.WriteUInt16LittleEndian(data[(offset + 2)..], 2);
        BinaryPrimitives.WriteUInt16LittleEndian(data[(offset + 4)..], 0);
        BinaryPrimitives.WriteUInt16LittleEndian(data[(offset + 6)..], 1);
    }

    /// <summary>Writes one explicitly supplied float pair in little-endian order.</summary>
    /// <param name="data">The fixture's writable storage.</param>
    /// <param name="offset">The authored byte offset.</param>
    /// <param name="x">The first component.</param>
    /// <param name="y">The second component.</param>
    private static void WriteVector2(Span<byte> data, int offset, float x, float y)
    {
        BinaryPrimitives.WriteSingleLittleEndian(data[offset..], x);
        BinaryPrimitives.WriteSingleLittleEndian(data[(offset + 4)..], y);
    }

    /// <summary>Writes one explicitly supplied float triplet in little-endian order.</summary>
    /// <param name="data">The fixture's writable storage.</param>
    /// <param name="offset">The authored byte offset.</param>
    /// <param name="x">The first component.</param>
    /// <param name="y">The second component.</param>
    /// <param name="z">The third component.</param>
    private static void WriteVector3(Span<byte> data, int offset, float x, float y, float z)
    {
        WriteVector2(data, offset, x, y);
        BinaryPrimitives.WriteSingleLittleEndian(data[(offset + 8)..], z);
    }

    /// <summary>Wraps supplied bytes in an independently encoded twelve-byte RenderWare chunk header.</summary>
    /// <param name="type">The literal chunk type.</param>
    /// <param name="parts">The exact ordered payload parts.</param>
    /// <returns>A header and its complete declared payload.</returns>
    private static byte[] Chunk(uint type, params byte[][] parts)
    {
        var payload = Combine(parts);
        var result = new byte[12 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(result, type);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), 0x0310);
        payload.CopyTo(result, 12);
        return result;
    }

    /// <summary>Concatenates encoded chunks without inspecting their declarations.</summary>
    /// <param name="parts">The source-ordered byte arrays.</param>
    /// <returns>One array containing every supplied byte.</returns>
    private static byte[] Combine(params byte[][] parts)
    {
        var result = new byte[parts.Sum(part => part.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }
        return result;
    }

    /// <summary>Projects a public triangle into independently assertable corner and material values.</summary>
    /// <param name="triangle">The parsed triangle.</param>
    /// <returns>Its three corners followed by its unadjusted material index.</returns>
    private static (int, int, int, int) TriangleValues(RwTriangle triangle) =>
        (triangle.V0, triangle.V1, triangle.V2, triangle.MaterialIndex);

    /// <summary>Projects a public vertex color into its four stored channels.</summary>
    /// <param name="color">The parsed vertex color.</param>
    /// <returns>The source RGBA values.</returns>
    private static (byte, byte, byte, byte) ColorValues(RwVertexColor color) =>
        (color.R, color.G, color.B, color.A);
}
