// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>Decodes the four corners and camera-facing parameters of one level-MDL billboard.</summary>
internal static class Ps2GeomBillboardDecoder
{
    internal static (Ps2Vertex[] Vertices, int VifStart, int VifEnd, Ps2BillboardDescriptor Descriptor)?
        Decode(byte[] data, int start, int end)
    {
        if (start < 0 || end > data.Length || end < start)
        {
            return null;
        }

        var stmod = false;
        var geometry = -1;
        var texCoords = -1;
        var colors = -1;
        var tagAddress = -1;
        Ps2BillboardKind? dispatched = null;
        for (var offset = start; offset <= end - 4; offset = Ps2GeomVifVertexDecoder.VifNextCode(data, offset, end))
        {
            var command = data[offset + 3] & 0x7F;
            var count = data[offset + 2];
            var immediate = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));
            var address = immediate & 0x3FF;
            var payload = offset + 4;
            if (command == 0x14)
            {
                if (geometry < 0 || (dispatched.HasValue && immediate != 8))
                {
                    return null;
                }
                return DecodeQuad(data, geometry, texCoords, colors, dispatched, start, end);
            }
            if (command is 0x15 or 0x17)
            {
                return null;
            }
            if (command == 0x05)
            {
                stmod = (immediate & 3) == 1;
            }
            else if (command == 0x6C && count == 1 && payload <= end - 16)
            {
                var kind = ReadDispatch(data.AsSpan(payload, 16));
                if (kind.HasValue)
                {
                    dispatched = kind;
                    tagAddress = address;
                    geometry = texCoords = colors = -1;
                }
            }
            else if (command == 0x6C && count == 4 && !stmod && payload <= end - 64
                     && (tagAddress < 0 || address == ((tagAddress + 3) & 0x3FF)))
            {
                geometry = payload;
            }
            else if (tagAddress >= 0 && count == 4)
            {
                // Masked V2_32 writes S and T; V4_8 writes four unsigned vertex channels.
                if (command == 0x74 && address == ((tagAddress + 1) & 0x3FF) && payload <= end - 32)
                {
                    texCoords = payload;
                }
                else if (command == 0x6E && address == ((tagAddress + 2) & 0x3FF) && payload <= end - 16)
                {
                    colors = payload;
                }
            }
        }
        return null;
    }

    private static Ps2BillboardKind? ReadDispatch(ReadOnlySpan<byte> tag)
    {
        // Four PACKED vertices, each with ST, RGBAQ and XYZ2. The VU dispatch address is
        // stored in the GIF tag's reserved bits. THAW's retail microprogram branches at
        // slots 80/82/84; only the latter two routines read the fourth geometry quadword.
        var word = BinaryPrimitives.ReadUInt32LittleEndian(tag[4..]);
        if (BinaryPrimitives.ReadUInt16LittleEndian(tag) != 0x8004 || (word >> 26) != 12 ||
            (word & 0x4000) == 0 || ((word >> 15) & 7) != 4 ||
            (BinaryPrimitives.ReadUInt32LittleEndian(tag[8..]) & 0xFFF) != 0x512 ||
            BinaryPrimitives.ReadUInt16LittleEndian(tag[12..]) != 12)
        {
            return null;
        }
        return (word & 0x7FF) switch
        {
            80 => Ps2BillboardKind.ScreenAligned,
            82 => Ps2BillboardKind.LongAxis,
            84 => Ps2BillboardKind.ShortAxis,
            _ => null
        };
    }

    private static (Ps2Vertex[], int, int, Ps2BillboardDescriptor)? DecodeQuad(byte[] data, int geometry,
        int texCoords, int colors, Ps2BillboardKind? dispatched, int start, int end)
    {
        var positions = data.AsSpan(geometry, 64);
        var anchor = ReadVector(positions);
        var size = new Vector2(BinaryPrimitives.ReadSingleLittleEndian(positions[16..]),
            BinaryPrimitives.ReadSingleLittleEndian(positions[20..]));
        var pivot = ReadVector(positions[32..]);
        var axis = dispatched == Ps2BillboardKind.ScreenAligned ? Vector3.Zero : ReadVector(positions[48..]);
        if (!IsFinite(anchor) || !IsFinite(pivot) || !IsFinite(axis) ||
            !(size.X is > 0 and <= 10000 && size.Y is > 0 and <= 10000))
        {
            return null;
        }
        // Older packets without a recognized dispatch tag use the original static-quad interpretation.
        var axisLength = axis.LengthSquared();
        var kind = dispatched ?? (axisLength < 1e-6f ? Ps2BillboardKind.ScreenAligned : Ps2BillboardKind.LongAxis);
        if (kind != Ps2BillboardKind.ScreenAligned && (!float.IsFinite(axisLength) || axisLength <= 0))
        {
            return null;
        }
        var descriptor = new Ps2BillboardDescriptor(anchor, size, pivot, axis, kind)
        {
            HasRetailDispatch = dispatched.HasValue
        };
        var center = anchor;
        if (kind != Ps2BillboardKind.ScreenAligned)
        {
            center += Vector3.Normalize(axis) * pivot.Z;
        }
        var vertices = new Ps2Vertex[4];
        for (var i = 0; i < vertices.Length; i++)
        {
            var corner = new Vector2(i & 1, i >> 1);
            var uv = corner;
            if (texCoords >= 0)
            {
                var pair = data.AsSpan(texCoords + i * 8, 8);
                uv = new Vector2(BinaryPrimitives.ReadSingleLittleEndian(pair),
                    BinaryPrimitives.ReadSingleLittleEndian(pair[4..]));
                if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y))
                {
                    return null;
                }
            }
            var rgba = colors >= 0 ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(colors + i * 4)) : 0x80808080u;
            var offset = (corner - new Vector2(0.5f)) * size;
            vertices[i] = new Ps2Vertex(center + new Vector3(offset, 0), Vector3.UnitZ,
                (byte)rgba, (byte)(rgba >> 8), (byte)(rgba >> 16), (byte)(rgba >> 24),
                uv.X, uv.Y, false, colors >= 0, true, i < 2);
        }
        return (vertices, start, end, descriptor);
    }

    private static Vector3 ReadVector(ReadOnlySpan<byte> bytes) =>
        new(BinaryPrimitives.ReadSingleLittleEndian(bytes), BinaryPrimitives.ReadSingleLittleEndian(bytes[4..]),
            BinaryPrimitives.ReadSingleLittleEndian(bytes[8..]));

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
