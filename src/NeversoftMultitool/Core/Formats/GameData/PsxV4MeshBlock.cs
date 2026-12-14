// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>One stored vertex of a version-4 mesh: three signed coordinates and the type word.</summary>
/// <param name="X">The stored X.</param>
/// <param name="Y">The stored Y; a stitched reference keeps its source's number here.</param>
/// <param name="Z">The stored Z.</param>
/// <param name="Type">The type word: 1 marks a stitch source, 2 a stitched reference.</param>
internal readonly record struct PsxV4Vertex(short X, short Y, short Z, ushort Type);

/// <summary>The bounding box a version-4 mesh header stores, in the order it stores it.</summary>
internal readonly record struct PsxV4Bounds(short XMax, short XMin, short YMax, short YMin, short ZMax, short ZMin);

/// <summary>One mesh block of a PlayStation version-4 model, copied from its file so it can be edited and written.</summary>
/// <remarks>
///     A block is a 28-byte header (u16 flags, vertex, normal and face counts; u32; 12 bytes of bounds; s16 LOD
///     distance; u16 next LOD), 8-byte vertices, 8-byte normals, then faces that each state their own length at +2.
///     A face holds its four vertex numbers in bytes 4 to 7 and four colour bytes in bytes 8 to 11, which a Gouraud
///     face (flag 0x800) reads as indexes into the file's colour table. A face with texture bits (flags &amp; 3)
///     carries its texture index, an index into the file's texture-hash table, as a u32 at +16.
/// </remarks>
internal sealed class PsxV4MeshBlock
{
    internal const int HeaderSize = 28;
    internal const ushort NoLod = 0xFFFF;
    internal const ushort TriangleFace = 0x0010;
    internal const ushort GouraudFace = 0x0800;
    private const int BoundsOffset = 12;
    private const int VertexSize = 8;
    private const int NormalSize = 8;
    private const int FaceHeaderSize = 16;
    private const int TexturedFaceSize = 28;
    private const int FaceCornerOffset = 4;
    private const int FaceColourOffset = 8;
    private const int FaceTextureOffset = 16;
    private const ushort TextureBits = 0x0003;
    private readonly byte[] _bytes;
    private readonly int[] _faces;

    private PsxV4MeshBlock(byte[] bytes, int[] faces)
    {
        _bytes = bytes;
        _faces = faces;
    }

    internal ReadOnlySpan<byte> Bytes => _bytes;

    internal int VertexCount => BinaryPrimitives.ReadUInt16LittleEndian(_bytes.AsSpan(2));

    internal int NormalCount => BinaryPrimitives.ReadUInt16LittleEndian(_bytes.AsSpan(4));

    internal int FaceCount => _faces.Length;

    /// <summary>The mesh number of the next level of detail, or <see cref="NoLod" />.</summary>
    internal ushort NextLod
    {
        get => BinaryPrimitives.ReadUInt16LittleEndian(_bytes.AsSpan(26));
        set => BinaryPrimitives.WriteUInt16LittleEndian(_bytes.AsSpan(26), value);
    }

    /// <summary>The mesh flag word; bit 0x20 is the hidden flag the Create-A-Skater editor sets and clears.</summary>
    internal ushort Flags
    {
        get => BinaryPrimitives.ReadUInt16LittleEndian(_bytes);
        set => BinaryPrimitives.WriteUInt16LittleEndian(_bytes, value);
    }

    /// <summary>Reads the block that starts at <paramref name="offset" />, walking its faces to find its end.</summary>
    /// <exception cref="InvalidDataException">The block or one of its faces runs past the data.</exception>
    internal static PsxV4MeshBlock Read(ReadOnlySpan<byte> data, int offset)
    {
        if (offset < 0 || offset > data.Length - HeaderSize)
        {
            throw new InvalidDataException($"Mesh block at 0x{offset:X} is outside the file.");
        }

        var header = data[offset..];
        int vertices = BinaryPrimitives.ReadUInt16LittleEndian(header[2..]);
        int normals = BinaryPrimitives.ReadUInt16LittleEndian(header[4..]);
        int faceCount = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
        var cursor = HeaderSize + (vertices * VertexSize) + (normals * NormalSize);
        var faces = new int[faceCount];
        for (var face = 0; face < faceCount; face++)
        {
            if (cursor > data.Length - offset - FaceHeaderSize)
            {
                throw new InvalidDataException($"Face {face} of the mesh block at 0x{offset:X} is outside the file.");
            }

            int flags = BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + cursor)..]);
            int length = BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + cursor + 2)..]);
            var minimum = (flags & TextureBits) != 0 ? TexturedFaceSize : FaceHeaderSize;
            if (length < minimum || length > data.Length - offset - cursor)
            {
                throw new InvalidDataException(
                    $"Face {face} of the mesh block at 0x{offset:X} states {length} bytes.");
            }

            faces[face] = cursor;
            cursor += length;
        }

        return new PsxV4MeshBlock(data.Slice(offset, cursor).ToArray(), faces);
    }

    internal PsxV4Vertex Vertex(int index)
    {
        var at = _bytes.AsSpan(VertexOffset(index));
        return new PsxV4Vertex(BinaryPrimitives.ReadInt16LittleEndian(at), BinaryPrimitives.ReadInt16LittleEndian(at[2..]),
            BinaryPrimitives.ReadInt16LittleEndian(at[4..]), BinaryPrimitives.ReadUInt16LittleEndian(at[6..]));
    }

    internal void SetVertex(int index, PsxV4Vertex vertex)
    {
        var at = _bytes.AsSpan(VertexOffset(index));
        BinaryPrimitives.WriteInt16LittleEndian(at, vertex.X);
        BinaryPrimitives.WriteInt16LittleEndian(at[2..], vertex.Y);
        BinaryPrimitives.WriteInt16LittleEndian(at[4..], vertex.Z);
        BinaryPrimitives.WriteUInt16LittleEndian(at[6..], vertex.Type);
    }

    /// <summary>Clears the Z of normal <paramref name="index" />, when the mesh has that normal.</summary>
    internal void ClearNormalZ(int index)
    {
        if ((uint)index < (uint)NormalCount)
        {
            var offset = HeaderSize + (VertexCount * VertexSize) + (index * NormalSize) + 4;
            BinaryPrimitives.WriteInt16LittleEndian(_bytes.AsSpan(offset), 0);
        }
    }

    /// <summary>The mesh's stored bounding box.</summary>
    internal PsxV4Bounds Bounds
    {
        get
        {
            var at = _bytes.AsSpan(BoundsOffset);
            return new PsxV4Bounds(Read16(at, 0), Read16(at, 1), Read16(at, 2), Read16(at, 3), Read16(at, 4), Read16(at, 5));
        }
        set
        {
            var at = _bytes.AsSpan(BoundsOffset);
            short[] values = [value.XMax, value.XMin, value.YMax, value.YMin, value.ZMax, value.ZMin];
            for (var i = 0; i < values.Length; i++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(at[(i * 2)..], values[i]);
            }
        }
    }

    /// <summary>Normal <paramref name="index" />: three signed components and the word after them.</summary>
    internal PsxV4Vertex Normal(int index)
    {
        var at = _bytes.AsSpan(NormalOffset(index));
        return new PsxV4Vertex(BinaryPrimitives.ReadInt16LittleEndian(at), BinaryPrimitives.ReadInt16LittleEndian(at[2..]),
            BinaryPrimitives.ReadInt16LittleEndian(at[4..]), BinaryPrimitives.ReadUInt16LittleEndian(at[6..]));
    }

    internal void SetNormal(int index, PsxV4Vertex normal)
    {
        var at = _bytes.AsSpan(NormalOffset(index));
        BinaryPrimitives.WriteInt16LittleEndian(at, normal.X);
        BinaryPrimitives.WriteInt16LittleEndian(at[2..], normal.Y);
        BinaryPrimitives.WriteInt16LittleEndian(at[4..], normal.Z);
        BinaryPrimitives.WriteUInt16LittleEndian(at[6..], normal.Type);
    }

    internal ushort FaceFlags(int face) => BinaryPrimitives.ReadUInt16LittleEndian(_bytes.AsSpan(_faces[face]));

    internal void SetFaceFlags(int face, ushort flags) => BinaryPrimitives.WriteUInt16LittleEndian(_bytes.AsSpan(_faces[face]), flags);

    /// <summary>The vertex number of corner <paramref name="corner" /> (0 to 3) of face <paramref name="face" />.</summary>
    internal int FaceCorner(int face, int corner) => _bytes[_faces[face] + FaceCornerOffset + Corner(corner)];

    /// <summary>Colour byte <paramref name="corner" /> (0 to 3) of face <paramref name="face" />.</summary>
    internal byte FaceColour(int face, int corner) => _bytes[_faces[face] + FaceColourOffset + Corner(corner)];

    /// <summary>Sets colour byte <paramref name="corner" /> (0 to 3) of face <paramref name="face" />.</summary>
    internal void SetFaceColour(int face, int corner, byte colour) => _bytes[_faces[face] + FaceColourOffset + Corner(corner)] = colour;

    /// <summary>The texture-hash index of face <paramref name="face" />, or null for a face without a texture.</summary>
    internal int? FaceTextureIndex(int face)
    {
        var at = _bytes.AsSpan(_faces[face]);
        return (BinaryPrimitives.ReadUInt16LittleEndian(at) & TextureBits) == 0
            ? null
            : (int)BinaryPrimitives.ReadUInt32LittleEndian(at[FaceTextureOffset..]);
    }

    /// <summary>Sets the texture-hash index of a face with a texture.</summary>
    /// <exception cref="InvalidOperationException">The face has no texture.</exception>
    internal void SetFaceTextureIndex(int face, int index)
    {
        var at = _bytes.AsSpan(_faces[face]);
        if ((BinaryPrimitives.ReadUInt16LittleEndian(at) & TextureBits) == 0)
        {
            throw new InvalidOperationException($"Face {face} has no texture.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(at[FaceTextureOffset..], (uint)index);
    }

    internal PsxV4MeshBlock Clone() => new((byte[])_bytes.Clone(), _faces);

    private int VertexOffset(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)VertexCount, nameof(index));
        return HeaderSize + (index * VertexSize);
    }

    private int NormalOffset(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)NormalCount, nameof(index));
        return HeaderSize + (VertexCount * VertexSize) + (index * NormalSize);
    }

    private static int Corner(int corner)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)corner, 3u, nameof(corner));
        return corner;
    }

    private static short Read16(ReadOnlySpan<byte> data, int index) => BinaryPrimitives.ReadInt16LittleEndian(data[(index * 2)..]);
}
