using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Decodes the bounded, cross-platform 32-bit-index BinMesh payload without changing compatibility geometry.</summary>
internal static class RwBinMeshParser
{
    internal const uint PluginId = 0x050E;
    private const string Incomplete = "An incomplete or unsupported DFF BinMesh plugin retains the compatibility viewer.";

    /// <summary>Validates the entire declared payload before allocating and publishing copied topology.</summary>
    /// <param name="payload">The exact borrowed plugin payload, excluding its RenderWare chunk header.</param>
    /// <param name="binMesh">The independently retained declaration, or null on refusal.</param>
    /// <param name="unsupportedReason">A reason to retain compatibility, or null on success.</param>
    /// <param name="cancellationToken">Cancels validation and copying; it is never retained.</param>
    /// <returns>Whether a complete supported declaration was decoded.</returns>
    internal static bool TryParse(ReadOnlySpan<byte> payload, [NotNullWhen(true)] out RwBinMesh? binMesh,
        out string? unsupportedReason, CancellationToken cancellationToken = default)
    {
        binMesh = null;
        unsupportedReason = Incomplete;
        cancellationToken.ThrowIfCancellationRequested();
        if (payload.Length < 12)
        {
            return false;
        }
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(payload);
        var meshCount = BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]);
        var totalIndices = BinaryPrimitives.ReadUInt32LittleEndian(payload[8..]);
        // Exact extent bounds all subsequent count-based allocations by bytes already present.
        if (flags > 1 || 12L + meshCount * 8L + totalIndices * 4L != payload.Length ||
            !ValidateBatches(payload, flags, meshCount, totalIndices, cancellationToken))
        {
            return false;
        }
        var meshes = new RwBinMeshBatch[(int)meshCount];
        var offset = 12;
        for (var mesh = 0; mesh < meshes.Length; mesh++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = (int)BinaryPrimitives.ReadUInt32LittleEndian(payload[offset..]);
            var material = (int)BinaryPrimitives.ReadUInt32LittleEndian(payload[(offset + 4)..]);
            offset += 8;
            var indices = new int[count];
            for (var index = 0; index < indices.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                indices[index] = (int)BinaryPrimitives.ReadUInt32LittleEndian(payload[offset..]);
                offset += 4;
            }
            meshes[mesh] = new RwBinMeshBatch(material, indices);
        }
        cancellationToken.ThrowIfCancellationRequested();
        binMesh = new RwBinMesh(flags, (int)totalIndices, meshes);
        unsupportedReason = null;
        return true;
    }

    /// <summary>Checks batch extents, count agreement and representable values without allocating from untrusted counts.</summary>
    private static bool ValidateBatches(ReadOnlySpan<byte> payload, uint flags, uint meshCount, uint totalIndices,
        CancellationToken cancellationToken)
    {
        var offset = 12;
        long observedIndices = 0;
        for (var mesh = 0u; mesh < meshCount; mesh++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (payload.Length - offset < 8)
            {
                return false;
            }
            var count = BinaryPrimitives.ReadUInt32LittleEndian(payload[offset..]);
            var material = BinaryPrimitives.ReadUInt32LittleEndian(payload[(offset + 4)..]);
            offset += 8;
            if (count > (payload.Length - offset) / 4 || material > int.MaxValue || flags == 0 && count % 3 != 0)
            {
                return false;
            }
            observedIndices += count;
            for (var index = 0u; index < count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (BinaryPrimitives.ReadUInt32LittleEndian(payload[offset..]) > int.MaxValue)
                {
                    return false;
                }
                offset += 4;
            }
        }
        return offset == payload.Length && observedIndices == totalIndices;
    }
}
