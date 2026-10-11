using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Retains exact clip occurrences, skips, publications and the original fail-stop interruption after execution drains.</summary>
internal sealed class GbaClipExportBatchResult
{
    /// <summary>Freezes the plan and confirmed returns; source references remain borrowed under the original action leases.</summary>
    /// <param name="items">Original selected order and provenance.</param>
    /// <param name="results">Returned results, including a publication immediately preceding cancellation.</param>
    /// <param name="interruptedIndex">Active clip without a normal return, or null for interruption between clips.</param>
    /// <param name="failure">Original terminal parsing, writing or cancellation exception, or null.</param>
    internal GbaClipExportBatchResult(IReadOnlyList<GbaClipExportRequest> items,
        IReadOnlyList<SequentialOperationItemResult<GbaClipExportRequest, GbaClipExportResult>> results,
        int? interruptedIndex, Exception? failure)
    {
        Items = Array.AsReadOnly(items.ToArray());
        Results = Array.AsReadOnly(results.ToArray());
        InterruptedIndex = interruptedIndex;
        Failure = failure;
    }

    /// <summary>Original planned occurrences; equal names and sources are not collapsed here.</summary>
    internal IReadOnlyList<GbaClipExportRequest> Items { get; }
    /// <summary>Confirmed returned publications and skips in original order.</summary>
    internal IReadOnlyList<SequentialOperationItemResult<GbaClipExportRequest, GbaClipExportResult>> Results { get; }
    /// <summary>Exact active clip that failed before returning, or null when none was interrupted.</summary>
    internal int? InterruptedIndex { get; }
    /// <summary>Original terminal failure, including cancellation; no earlier outputs are rolled back.</summary>
    internal Exception? Failure { get; }
}
