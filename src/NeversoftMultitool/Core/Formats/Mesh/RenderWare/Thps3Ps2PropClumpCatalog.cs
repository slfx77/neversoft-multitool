// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using Slfx77.Multitool.Media.RenderWare;
using static NeversoftMultitool.Core.Formats.Mesh.RenderWare.RwChunkReader;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Reads the concatenated PS2 park clumps in physical stream order. Only selected geometry is decoded.</summary>
internal static class Thps3Ps2PropClumpCatalog
{
    private const int Header = RenderWareChunkReader.HeaderSize;
    private const uint OriginalLibrary = 0x310;

    internal static Dictionary<uint, RwDffClump> Read(Stream stream, HashSet<uint> wanted, CancellationToken token)
    {
        var result = new Dictionary<uint, RwDffClump>();
        var seen = new HashSet<uint>();
        var remaining = stream.Length;
        Span<byte> header = stackalloc byte[Header];
        while (remaining > 0)
        {
            ReadExactly(stream, header, token);
            if (!RenderWareChunkReader.TryReadHeader(header, 0, Header, out var root) ||
                root.Type != RW_CLUMP || root.LibraryId != OriginalLibrary ||
                root.DeclaredSize > int.MaxValue - 2 * Header || root.DeclaredSize + 2L * Header > remaining)
            {
                throw Bad();
            }
            var declaredEnd = Header + (int)root.DeclaredSize;
            var bytes = new byte[declaredEnd + Header];
            header.CopyTo(bytes);
            ReadExactly(stream, bytes.AsSpan(Header, (int)root.DeclaredSize), token);
            var cursor = Header;
            var declared = bytes.AsSpan(0, declaredEnd);
            var structure = Child(declared, ref cursor, RW_STRUCT);
            if (structure.Length != 4 || BinaryPrimitives.ReadUInt32LittleEndian(structure) != 1)
            {
                throw Bad();
            }
            Child(declared, ref cursor, RW_FRAME_LIST);
            var geometry = Child(declared, ref cursor, RW_GEOMETRY_LIST);
            var atomic = Child(declared, ref cursor, RW_ATOMIC);

            // The root size counts the final extension payload, omitting its twelve-byte chunk header.
            // Require the actual child type, length, library and complete catalog plugin before accepting this boundary.
            if (!RenderWareChunkReader.TryReadHeader(declared, cursor, declaredEnd, out var final) ||
                final.Type != RW_EXTENSION || final.LibraryId != OriginalLibrary ||
                final.DeclaredSize != declaredEnd - cursor)
            {
                throw Bad();
            }
            ReadExactly(stream, bytes.AsSpan(declaredEnd), token);
            var extension = Child(bytes, ref cursor, RW_EXTENSION);
            if (cursor != bytes.Length || !RwFreshPs2SourceMetadata.TryReadClump(extension, out var identity) ||
                identity is not { CatalogKey: { } key, HasInactiveFrameCatalog: false })
            {
                throw Bad();
            }
            remaining -= cursor;
            if (!wanted.Contains(key))
            {
                continue;
            }
            if (!seen.Add(key))
            {
                result.Remove(key);
                continue;
            }
            if (!AdmitsRigidData(geometry, atomic, token))
            {
                continue;
            }
            // Adapt only this private, fully delimited clump to the standalone parser's parent-size convention.
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)(bytes.Length - Header));
            var clump = RwDffFile.Parse(bytes);
            if (clump.NativePreviewUnsupportedReason is null && clump.FreshPs2Metadata?.CatalogKey == key &&
                clump.Frames is [{ ParentIndex: -1 } frame] && RwSkinBindMatrix.FiniteAffine(frame.LocalTransform) &&
                clump.Atomics is [{ FrameIndex: 0, GeometryIndex: 0, SkinData: null, Flags: 5 }] &&
                clump.Geometries is [{ Materials.Length: > 0, Triangles.Length: > 0 } mesh] &&
                mesh.Triangles.All(tri => tri.V0 < mesh.Vertices.Length && tri.V1 < mesh.Vertices.Length &&
                                          tri.V2 < mesh.Vertices.Length && tri.MaterialIndex < mesh.Materials.Length))
            {
                result.Add(key, clump);
            }
        }
        token.ThrowIfCancellationRequested();
        return result;
    }

    private static bool AdmitsRigidData(ReadOnlySpan<byte> list, ReadOnlySpan<byte> atomic, CancellationToken token)
    {
        var cursor = 0;
        var count = Child(list, ref cursor, RW_STRUCT);
        var geometry = Child(list, ref cursor, RW_GEOMETRY);
        if (cursor != list.Length || count.Length != 4 || BinaryPrimitives.ReadUInt32LittleEndian(count) != 1)
        {
            return false;
        }
        cursor = 0;
        var data = Child(geometry, ref cursor, RW_STRUCT);
        if (!RenderWareGeometryPrefixReader.TryRead(data, new RenderWareGeometryPrefixLayout(true, true, 1), out var prefix, token) ||
            prefix.RawMorphTargetCount != 1 || prefix.RawFlags != 0x7D || prefix.TriangleCount == 0 || prefix.VertexCount == 0 ||
            !RenderWareGeometryMorphReader.TryRead(prefix.MorphData, prefix.VertexCount, out var morph, token) ||
            !morph.HasPositions || !morph.HasNormals || morph.ByteLength != prefix.MorphData.Length)
        {
            return false;
        }
        cursor = 0;
        var link = Child(atomic, ref cursor, RW_STRUCT);
        var plugins = Child(atomic, ref cursor, RW_EXTENSION);
        if (cursor != atomic.Length || link.Length != 16)
        {
            return false;
        }
        cursor = 0;
        var effects = Child(plugins, ref cursor, 0x120);
        var constructor = Child(plugins, ref cursor, RW_NS_MATERIAL_PLG);
        return cursor == plugins.Length &&
               RwFreshPs2SourceMetadata.IsDefaultAtomic(0x120, OriginalLibrary, effects) &&
               RwFreshPs2SourceMetadata.IsDefaultAtomic(RW_NS_MATERIAL_PLG, OriginalLibrary, constructor);
    }

    private static ReadOnlySpan<byte> Child(ReadOnlySpan<byte> source, scoped ref int cursor, uint expected)
    {
        var start = cursor;
        if (!RenderWareChunkReader.TryReadChunk(source, ref cursor, source.Length, out var header, out _) ||
            header.Type != expected || header.LibraryId != OriginalLibrary)
        {
            throw Bad();
        }
        return source[(start + Header)..cursor];
    }

    private static void ReadExactly(Stream stream, Span<byte> destination, CancellationToken token)
    {
        while (!destination.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            var read = stream.Read(destination[..Math.Min(destination.Length, 64 * 1024)]);
            if (read == 0)
            {
                throw new EndOfStreamException("Incomplete THPS3 PS2 park clump.");
            }
            destination = destination[read..];
        }
    }

    private static InvalidDataException Bad() => new("Invalid THPS3 PS2 park clump catalog boundary.");
}
