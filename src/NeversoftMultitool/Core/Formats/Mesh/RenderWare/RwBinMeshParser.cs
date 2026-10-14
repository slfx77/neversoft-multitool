using System.Diagnostics.CodeAnalysis;
using Slfx77.Multitool.Media.RenderWare;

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
        if (!RenderWareBinMeshReader.TryRead(payload, out var view, cancellationToken) ||
            view.Flags > 1 || !view.TotalAgrees || !ValidateBatches(view, cancellationToken))
        {
            return false;
        }
        var meshes = new RwBinMeshBatch[view.BatchCount];
        var mesh = 0;
        foreach (var batch in view)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var indices = new int[batch.IndexCount];
            for (var index = 0; index < indices.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                indices[index] = (int)batch.GetIndex(index);
            }
            meshes[mesh++] = new RwBinMeshBatch((int)batch.MaterialIndex, indices);
        }
        cancellationToken.ThrowIfCancellationRequested();
        binMesh = new RwBinMesh(view.Flags, (int)view.ActualTotalIndices, meshes);
        unsupportedReason = null;
        return true;
    }

    /// <summary>Applies NMT's topology admission to the complete raw structure supplied by Shared.</summary>
    /// <param name="view">The borrowed validated batches; Shared retains raw unsigned declarations.</param>
    /// <param name="cancellationToken">Cancels before any independently owned arrays are published.</param>
    /// <returns>Whether every list is triangular and every material and index fits NMT's signed representation.</returns>
    private static bool ValidateBatches(RenderWareBinMeshView view, CancellationToken cancellationToken)
    {
        foreach (var batch in view)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (batch.MaterialIndex > int.MaxValue || view.Flags == 0 && batch.IndexCount % 3 != 0)
            {
                return false;
            }
            for (var index = 0; index < batch.IndexCount; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (batch.GetIndex(index) > int.MaxValue)
                {
                    return false;
                }
            }
        }
        return true;
    }
}
