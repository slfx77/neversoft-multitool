using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Observed Mascot Capsule MBAC v5 model profiles in Downhill Jam J2ME.</summary>
public sealed class MascotCapsuleModel
{
    public const int MaximumFileSize = 4 * 1024 * 1024;

    public required byte[] Formats { get; init; }
    public required Pattern[] Patterns { get; init; }
    public required IntVector[] Vertices { get; init; }
    public required IntVector[] Normals { get; init; }
    public required Polygon[] Polygons { get; init; }
    public required Bone[] Bones { get; init; }
    public required Padding[] SectionPadding { get; init; }
    public required byte[] Footer { get; init; }
    public int FooterOffset { get; init; }
    public int VertexOffset { get; init; }
    public int NormalOffset { get; init; }
    public int PolygonOffset { get; init; }
    public int BoneOffset { get; init; }
    public int MaterialBits { get; init; }
    public int IndexBits { get; init; }
    public int UvBits { get; init; }
    public int TriangleCount { get; init; }
    public int QuadCount { get; init; }

    public static bool HasSupportedHeader(ReadOnlySpan<byte> data)
    {
        return data.Length >= 8
               && data[..4].SequenceEqual("MB\u0005\0"u8)
               && data[4] == 2 && data[5] is 0 or 2 && data[6] == 3 && data[7] == 1;
    }

    public static MascotCapsuleModel Parse(ReadOnlySpan<byte> data, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (data.Length > MaximumFileSize || data.Length < 46 || !HasSupportedHeader(data))
        {
            throw new InvalidDataException("Unsupported or truncated MBAC v5 profile");
        }
        // The footer is opaque and must never satisfy a truncated field read.
        var reader = new BitReader(data[..^20]);
        reader.ReadBits(32);
        byte[] formats =
        [
            (byte)reader.ReadBits(8), (byte)reader.ReadBits(8),
            (byte)reader.ReadBits(8), (byte)reader.ReadBits(8)
        ];
        var vertexCount = reader.U16();
        var triangles = reader.U16();
        var quads = reader.U16();
        var boneCount = reader.U16();
        var coloredTriangles = reader.U16();
        var coloredQuads = reader.U16();
        var textureCount = reader.U16();
        var patternCount = reader.U16();
        var colorCount = reader.U16();
        if (vertexCount is < 1 or > 21845 || boneCount < 1 || boneCount > vertexCount
            || coloredTriangles != 0 || coloredQuads != 0 || textureCount != 1 || colorCount != 0
            || patternCount is not (1 or 7) || triangles + quads > 65536)
        {
            throw new InvalidDataException("Unsupported MBAC counts or resource budget");
        }

        reader.RequireBits(checked(patternCount * 64 + vertexCount * 24 + boneCount * 224));
        var patterns = new Pattern[patternCount];
        var triangleSum = 0;
        var quadSum = 0;
        for (var i = 0; i < patternCount; i++)
        {
            var colouredPatterns = reader.U16();
            var colouredVertices = reader.U16();
            if (colouredPatterns != 0 || colouredVertices != 0)
            {
                throw new InvalidDataException("MBAC coloured pattern counts are unsupported");
            }

            patterns[i] = new Pattern(reader.U16(), reader.U16());
            triangleSum += patterns[i].TriangleCount;
            quadSum += patterns[i].QuadCount;
        }

        if (triangleSum != triangles || quadSum != quads)
        {
            throw new InvalidDataException("MBAC pattern coverage differs from polygon counts");
        }

        var vertexOffset = reader.ByteOffset;
        var vertices = new IntVector[vertexCount];
        var vertexCursor = 0;
        while (vertexCursor < vertexCount)
        {
            token.ThrowIfCancellationRequested();
            var chunk = reader.ReadBits(8);
            var count = (chunk & 63) + 1;
            var width = (chunk >> 6) switch { 0 => 8, 1 => 10, 2 => 13, _ => 16 };
            if (count > vertexCount - vertexCursor)
            {
                throw new InvalidDataException("MBAC vertex chunk exceeds its declared array");
            }

            reader.RequireBits(count * width * 3);
            for (var i = 0; i < count; i++)
            {
                vertices[vertexCursor++] = new IntVector(reader.SignedBits(width), reader.SignedBits(width),
                    reader.SignedBits(width));
            }
        }

        var vertexPadding = reader.Align();
        var normalOffset = reader.ByteOffset;
        var normals = formats[1] == 2 ? new IntVector[vertexCount] : [];
        for (var i = 0; i < normals.Length; i++)
        {
            if ((i & 255) == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            var x = reader.ReadBits(7);
            if (x == 64)
            {
                var axis = reader.ReadBits(3);
                normals[i] = axis switch
                {
                    0 => new IntVector(64, 0, 0),
                    1 => new IntVector(0, 64, 0),
                    2 => new IntVector(0, 0, 64),
                    3 => new IntVector(-64, 0, 0),
                    4 => new IntVector(0, -64, 0),
                    5 => new IntVector(0, 0, -64),
                    _ => throw new InvalidDataException("Invalid MBAC axis normal")
                };
            }
            else
            {
                x = (x & 64) != 0 ? x - 128 : x;
                var y = reader.SignedBits(7);
                var sign = reader.ReadBits(1);
                var squared = 4096 - x * x - y * y;
                var z = squared > 0 ? (int)Math.Floor(Math.Sqrt(squared) + 0.5) : 0;
                normals[i] = new IntVector(x, y, sign == 0 ? z : -z);
            }
        }

        var normalPadding = reader.Align();
        var polygonOffset = reader.ByteOffset;
        var materialBits = reader.ReadBits(8);
        var indexBits = reader.ReadBits(8);
        var uvBits = reader.ReadBits(8);
        var reserved = reader.ReadBits(8);
        if (materialBits > 16 || indexBits is < 1 or > 16 || uvBits is < 1 or > 8 || reserved != 0)
        {
            throw new InvalidDataException("Unsupported MBAC polygon bit widths");
        }

        reader.RequireBits(checked(triangles * (materialBits + 3 * (indexBits + uvBits * 2))
                                   + quads * (materialBits + 4 * (indexBits + uvBits * 2)) + boneCount * 224));
        var polygons = new Polygon[triangles + quads];
        for (var i = 0; i < polygons.Length; i++)
        {
            if ((i & 255) == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            var start = reader.BitOffset;
            var arity = i < triangles ? 3 : 4;
            var material = reader.ReadBits(materialBits);
            if ((material & 0xFC08) != 0)
            {
                throw new InvalidDataException("Unsupported MBAC polygon material flags");
            }

            var indices = new int[arity];
            var uv = new PixelUv[arity];
            for (var j = 0; j < arity; j++)
            {
                indices[j] = reader.ReadBits(indexBits);
                if (indices[j] >= vertexCount)
                {
                    throw new InvalidDataException("MBAC polygon references an absent vertex");
                }
            }

            for (var j = 0; j < arity; j++)
            {
                uv[j] = new PixelUv(reader.ReadBits(uvBits), reader.ReadBits(uvBits));
            }

            polygons[i] = new Polygon(start, material, indices, uv, 0, 0);
        }

        var triCursor = 0;
        var quadCursor = triangles;
        for (var i = 0; i < patterns.Length; i++)
        {
            for (var j = 0; j < patterns[i].TriangleCount; j++, triCursor++)
            {
                polygons[triCursor] = polygons[triCursor] with { PatternIndex = i };
            }

            for (var j = 0; j < patterns[i].QuadCount; j++, quadCursor++)
            {
                polygons[quadCursor] = polygons[quadCursor] with { PatternIndex = i };
            }
        }

        var polygonPadding = reader.Align();
        var boneOffset = reader.ByteOffset;
        reader.RequireBits(boneCount * 224);
        var bones = new Bone[boneCount];
        vertexCursor = 0;
        for (var i = 0; i < boneCount; i++)
        {
            token.ThrowIfCancellationRequested();
            var start = reader.ByteOffset;
            var count = reader.U16();
            var parent = reader.SignedBits(16);
            if (parent < -1 || parent >= i || count > vertexCount - vertexCursor)
            {
                throw new InvalidDataException("MBAC bone parent or contiguous vertex extent is invalid");
            }

            var affine = new short[12];
            for (var j = 0; j < 12; j++)
            {
                affine[j] = (short)reader.SignedBits(16);
            }

            bones[i] = new Bone(start, vertexCursor, count, parent, affine);
            vertexCursor += count;
        }

        if (vertexCursor != vertexCount || reader.BitOffset != (data.Length - 20) * 8)
        {
            throw new InvalidDataException("MBAC bone coverage or opaque footer position is invalid");
        }

        return new MascotCapsuleModel
        {
            Formats = formats,
            Patterns = patterns,
            Vertices = vertices,
            Normals = normals,
            Polygons = polygons,
            Bones = bones,
            Footer = data[^20..].ToArray(),
            FooterOffset = data.Length - 20,
            VertexOffset = vertexOffset,
            NormalOffset = normalOffset,
            PolygonOffset = polygonOffset,
            BoneOffset = boneOffset,
            MaterialBits = materialBits,
            IndexBits = indexBits,
            UvBits = uvBits,
            TriangleCount = triangles,
            QuadCount = quads,
            SectionPadding = [vertexPadding, normalPadding, polygonPadding]
        };
    }

    /// <summary>Static local-model transforms, without an MTRA action or scene placement.</summary>
    public Matrix4x4[] BuildStaticBoneTransforms()
    {
        return BuildBoneTransforms(default);
    }

    /// <summary>Native parent × stored bone × action composition, expressed as row-vector matrices.</summary>
    public Matrix4x4[] BuildPosedBoneTransforms(ReadOnlySpan<Matrix4x4> actionTransforms)
    {
        if (actionTransforms.Length != Bones.Length)
        {
            throw new ArgumentException("MTRA and MBAC bone counts must match exactly.", nameof(actionTransforms));
        }

        return BuildBoneTransforms(actionTransforms);
    }

    private Matrix4x4[] BuildBoneTransforms(ReadOnlySpan<Matrix4x4> actionTransforms)
    {
        var result = new Matrix4x4[Bones.Length];
        for (var i = 0; i < Bones.Length; i++)
        {
            var local = Bones[i].ToLocalTransform();
            if (!actionTransforms.IsEmpty)
            {
                local = actionTransforms[i] * local;
            }

            result[i] = Bones[i].Parent < 0 ? local : local * result[Bones[i].Parent];
        }

        return result;
    }

    public readonly record struct IntVector(int X, int Y, int Z)
    {
        public Vector3 ToVector3()
        {
            return new Vector3(X, Y, Z);
        }
    }

    public readonly record struct PixelUv(int U, int V);

    public sealed record Pattern(int TriangleCount, int QuadCount);

    public sealed record Padding(int BitOffset, int BitCount, int Value);

    public sealed record Polygon(
        int BitOffset,
        int Material,
        int[] Indices,
        PixelUv[] Uv,
        int PatternIndex,
        int TextureIndex);

    public sealed record Bone(int Offset, int VertexStart, int VertexCount, int Parent, short[] AffineRaw)
    {
        internal Matrix4x4 ToLocalTransform()
        {
            // Source matrices use column vectors; System.Numerics uses rows.
            var raw = AffineRaw;
            return new Matrix4x4(raw[0] / 4096f, raw[4] / 4096f, raw[8] / 4096f, 0,
                raw[1] / 4096f, raw[5] / 4096f, raw[9] / 4096f, 0,
                raw[2] / 4096f, raw[6] / 4096f, raw[10] / 4096f, 0,
                raw[3], raw[7], raw[11], 1);
        }
    }

    private ref struct BitReader(ReadOnlySpan<byte> bytes)
    {
        private readonly ReadOnlySpan<byte> _bytes = bytes;
        public int BitOffset { get; private set; }
        public int ByteOffset => BitOffset / 8;

        public void RequireBits(int count)
        {
            if (count < 0 || count > _bytes.Length * 8 - BitOffset)
            {
                throw new InvalidDataException($"Truncated MBAC field at bit {BitOffset}");
            }
        }

        public int ReadBits(int count)
        {
            if (count is < 0 or > 32)
            {
                throw new InvalidDataException("Invalid MBAC bit width");
            }

            RequireBits(count);
            uint value = 0;
            for (var i = 0; i < count; i++, BitOffset++)
            {
                value |= (uint)((_bytes[BitOffset / 8] >> (BitOffset & 7)) & 1) << i;
            }

            return unchecked((int)value);
        }

        public int SignedBits(int count)
        {
            var value = ReadBits(count);
            return (value << (32 - count)) >> (32 - count);
        }

        public int U16()
        {
            return ReadBits(16);
        }

        public Padding Align()
        {
            var start = BitOffset;
            var count = -start & 7;
            return new Padding(start, count, ReadBits(count));
        }
    }
}
