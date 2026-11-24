using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Owned version-six sector fields. The two vertex tables select a material color sequence (1–8,
/// with zero unassigned) and a zero-based starting key within that sequence (SLUS-20013 0x12B5BC–0x12B638).</summary>
internal sealed record RwBspSectorRenderInfo(float LodDistance, uint SectorKey, ushort Flags,
    ReadOnlyMemory<byte> VertexColorSequenceIndices, ReadOnlyMemory<byte> VertexColorStartKeyIndices)
{
    /// <summary>The loader keeps valid assignments. Applying them also requires installed keys on the current
    /// material (0x12B4E0), which gameplay can supply independently of the authored sector.</summary>
    internal bool HasVertexColorSequenceAssignments { get; } =
        VertexColorSequenceIndices.Span.IndexOfAnyExcept((byte)0) >= 0 &&
        VertexColorSequenceIndices.Span.IndexOfAnyExceptInRange((byte)0, (byte)8) < 0;

    internal static RwBspSectorRenderInfo? Read(ReadOnlySpan<byte> tail, int vertexCount)
    {
        // The original reads both byte-per-vertex tables only when the final presence byte is set.
        if (vertexCount < 0 || tail.Length < 11 || tail[10] > 1) return null;
        var tableLength = tail[10] == 0 ? 0 : vertexCount;
        if (tail.Length != 11 + 2L * tableLength) return null;
        return new RwBspSectorRenderInfo(BinaryPrimitives.ReadSingleLittleEndian(tail),
            BinaryPrimitives.ReadUInt32LittleEndian(tail[4..]), BinaryPrimitives.ReadUInt16LittleEndian(tail[8..]),
            tail.Slice(11, tableLength).ToArray(), tail[(11 + tableLength)..].ToArray());
    }
}
