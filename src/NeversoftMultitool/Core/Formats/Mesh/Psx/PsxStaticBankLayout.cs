// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>Validates the physical ranges used by the general PSX parser before it allocates a static mesh bank.</summary>
internal sealed class PsxStaticBankLayout
{
    internal const int MaximumSourceBytes = 1024 * 1024;
    internal const int MaximumObjects = 4096;
    internal const int MaximumMeshes = 4096;
    private const int ObjectTable = 12;
    private const int ObjectSize = 36;
    private const int MeshHeaderSize = 28;
    private const int FaceSize = 16;
    private const uint PaletteTag = 0x73424752; // RGBs

    private PsxStaticBankLayout(int[] meshOffsets, int paletteOffset, PsxIndexedBankLayout textures, PsxCharacterBankLayout? character)
    {
        MeshOffsets = meshOffsets;
        PaletteOffset = paletteOffset;
        Textures = textures;
        Character = character;
    }

    /// <summary>Original pointer-table order, including meshes shared by several object placements.</summary>
    internal int[] MeshOffsets { get; }

    /// <summary>Absolute byte offset of the first stored RGBs entry, or -1 when no palette was declared.</summary>
    internal int PaletteOffset { get; }
    internal PsxIndexedBankLayout Textures { get; }
    internal PsxCharacterBankLayout? Character { get; }

    internal static PsxStaticBankLayout Read(ReadOnlySpan<byte> bytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.Length > MaximumSourceBytes)
            throw new NotSupportedException("Static PSX inspection supports banks up to 1 MiB.");
        RequireRange(0, ObjectTable, bytes.Length);
        if (U32(bytes, 0) != 0x00020004)
            throw new NotSupportedException("Static PSX inspection requires a little-endian version-4 model bank.");

        var objects = U32(bytes, 8);
        RequireRange(ObjectTable, objects * (long)ObjectSize + 4, bytes.Length);
        if (objects is 0 or > MaximumObjects)
            throw new NotSupportedException("Static PSX inspection requires 1 to 4096 object placements.");
        var meshCountAt = ObjectTable + (int)objects * ObjectSize;
        var meshes = U32(bytes, meshCountAt);
        var table = meshCountAt + 4;
        RequireRange(table, meshes * 4L, bytes.Length);
        if (meshes is 0 or > MaximumMeshes)
            throw new NotSupportedException("Static PSX inspection requires 1 to 4096 meshes.");
        var endOfPointers = table + (int)meshes * 4;
        var metadata = CheckedOffset(U32(bytes, 4), endOfPointers, bytes.Length);
        var offsets = new int[(int)meshes];
        for (var index = 0; index < offsets.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            offsets[index] = CheckedOffset(U32(bytes, table + index * 4), endOfPointers, bytes.Length);
        }

        // A permutation of valid, disjoint mesh blocks costs the same to parse as sorted blocks.
        // Check each one against the next physical owner before ever visiting its records.
        var sorted = (int[])offsets.Clone();
        Array.Sort(sorted);
        var insertion = Array.BinarySearch(sorted, metadata);
        if (insertion >= 0)
            throw new InvalidDataException("The PSX metadata overlaps a mesh block.");
        var nextMesh = ~insertion;
        var metaEnd = nextMesh < sorted.Length ? sorted[nextMesh] : bytes.Length;
        var (palette, paletteCount, textures, character) = ReadMetadata(bytes, metadata, metaEnd, offsets.Length, (int)objects, token);
        for (var position = ObjectTable; position < meshCountAt; position += ObjectSize)
        {
            token.ThrowIfCancellationRequested();
            if (U16(bytes, position + 22) >= meshes)
                throw new InvalidDataException("A PSX object references a mesh outside the pointer table.");
            var objectPalette = U32(bytes, position + 32);
            if (objectPalette != 0 && (palette < 0 || objectPalette != (uint)palette))
                throw new NotSupportedException("Static PSX inspection supports only a single shared RGBs palette.");
        }

        for (var index = 0; index < sorted.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var limit = index + 1 < sorted.Length ? sorted[index + 1] : bytes.Length;
            if (sorted[index] < metadata) limit = Math.Min(limit, metadata);
            ValidateMesh(bytes, sorted[index], limit, paletteCount, textures.ImageByName.Length, character != null, token);
        }
        return new PsxStaticBankLayout(offsets, palette, textures, character);
    }

    private static (int Offset, int Count, PsxIndexedBankLayout Textures, PsxCharacterBankLayout? Character) ReadMetadata(
        ReadOnlySpan<byte> bytes, int at, int end, int meshes, int objects, CancellationToken token)
    {
        var palette = -1;
        var count = 0;
        RequireRange(at, 4, end);
        if (U32(bytes, at) == PaletteTag)
        {
            RequireRange(at, 8, end);
            var length = U32(bytes, at + 4);
            palette = at + 8;
            RequireRange(palette, length, end);
            if ((length & 3) != 0 || length > 256 * 4)
                throw new InvalidDataException("The PSX RGBs palette must contain up to 256 whole four-byte colors.");
            count = (int)length / 4;
            at = palette + (int)length;
            RequireRange(at, 4, end);
        }
        PsxCharacterBankLayout? character = null;
        if (U32(bytes, at) == PsxMeshFile.HierChunkV2Tag)
        {
            character = PsxCharacterBankLayout.Read(bytes, ref at, end, meshes, objects, token);
            RequireRange(at, 4, end);
        }
        if (U32(bytes, at) != uint.MaxValue)
            throw new NotSupportedException("The PSX bank contains tags outside the static or v4 0x2C/HIER character profiles.");
        RequireRange(at, 8 + meshes * 4, end);
        return (palette, count, PsxIndexedBankLayout.Read(bytes, at + 4 + meshes * 4, end, palette >= 0 ? 1 : 0, token), character);
    }

    private static void ValidateMesh(ReadOnlySpan<byte> bytes, int at, int end, int paletteCount, int imageNames,
        bool character, CancellationToken token)
    {
        RequireRange(at, MeshHeaderSize, end);
        var vertices = U16(bytes, at + 2);
        var normals = U16(bytes, at + 4);
        var faces = U16(bytes, at + 6);
        var vertexStart = at + MeshHeaderSize;
        var faceStart = vertexStart + 8 * (vertices + normals);
        RequireRange(vertexStart, 8 * (vertices + normals) + FaceSize * faces, end);
        if (vertices == 0 || normals == 0 || faces == 0)
            throw new NotSupportedException("Static PSX inspection requires drawable meshes with vertices, normals and faces.");
        if (U16(bytes, at + 26) != ushort.MaxValue)
            throw new NotSupportedException("Static PSX inspection does not project linked levels of detail.");
        if (!character && (U16(bytes, at) & 4) != 0)
            throw new NotSupportedException("Static PSX inspection does not project dynamic lighting.");
        for (var vertex = 0; vertex < vertices; vertex++)
        {
            token.ThrowIfCancellationRequested();
            var type = U16(bytes, vertexStart + vertex * 8 + 6);
            if (type != 0 && !(character && (PsxMeshSemantics.IsExactStitchSource(type) || PsxMeshSemantics.IsExactStitchedReference(type))))
                throw new NotSupportedException("Static PSX inspection supports ordinary positions only. Sprite, attachment and stitched vertices require their native dispatch.");
        }
        for (var face = 0; face < faces; face++)
        {
            token.ThrowIfCancellationRequested();
            faceStart += ValidateFace(bytes, faceStart, end, vertices, normals, paletteCount, imageNames, character);
        }
    }

    private static int ValidateFace(ReadOnlySpan<byte> bytes, int at, int end, int vertices, int normals,
        int paletteCount, int imageNames, bool character)
    {
        RequireRange(at, FaceSize, end);
        var flags = U16(bytes, at);
        var textured = (flags & PsxFaceFlags.TexturePayload) != 0;
        var size = textured ? 28 : FaceSize;
        if (character)
        {
            // THPS1 character draw records append two words for bit 3 and one word for bit 5.
            // Retain those words as packet state without inferring their rendering behavior.
            if ((flags & ~0x403F) != 0 || !textured)
                throw new NotSupportedException("The PSX character has draw state outside the supported textured packet profile.");
            if ((flags & 8) != 0) size += 8;
            if ((flags & 0x20) != 0) size += 4;
        }
        if (U16(bytes, at + 2) != size)
            throw new NotSupportedException("The PSX face packet length does not match its supported flag layout.");
        RequireRange(at, size, end);
        if (textured && U32(bytes, at + 16) >= imageNames)
            throw new InvalidDataException("A PSX packet's texture index is outside the name table.");
        if (PsxFaceFlags.IsInvisible(flags) || (flags & PsxFaceFlags.SemiTransparent) != 0 || (!character && (flags & 4) != 0))
            throw new NotSupportedException("Invisible, blended and dynamically lit PSX faces require their native render state.");
        if (U16(bytes, at + 12) >= normals)
            throw new InvalidDataException("A PSX packet's normal index is outside its mesh.");
        var corners = (flags & PsxFaceFlags.TriangleBit) == 0 ? 4 : 3;
        var gouraud = (flags & PsxFaceFlags.Gouraud) != 0;
        for (var corner = 0; corner < corners; corner++)
        {
            if (bytes[at + 4 + corner] >= vertices)
                throw new InvalidDataException("A PSX packet's vertex index is outside its mesh.");
            if (gouraud && bytes[at + 8 + corner] >= paletteCount)
                throw new InvalidDataException("A PSX Gouraud color refers outside the bank's RGBs palette.");
        }
        var command = (corners == 4 ? 0x28 : 0x20) | (textured ? 4 : 0);
        if (!gouraud && bytes[at + 11] != command)
            throw new NotSupportedException("Static PSX inspection requires an ordinary flat triangle or quad command.");
        return size;
    }

    private static int CheckedOffset(uint offset, int minimum, int length)
    {
        if (offset < minimum || offset >= length)
            throw new InvalidDataException("A PSX block pointer is outside the data after the model directory.");
        return (int)offset;
    }

    private static void RequireRange(int start, long count, int end)
    {
        if (start > end || count > end - start)
            throw new InvalidDataException("A PSX section exceeds its physical extent or overlaps another section.");
    }

    private static ushort U16(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);

    private static uint U32(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
}
