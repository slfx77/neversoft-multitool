using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Script;

/// <summary>Retains a completed script publication whose ordinary result was suppressed by cancellation.</summary>
/// <param name="Request">The exact original occurrence; this receipt acquires no input lease.</param>
/// <param name="Outcome">The writer's successful script statistics, without changing legacy completion counts.</param>
/// <param name="Publication">The actual committed byte count returned by Shared, without rescanning text or output.</param>
internal sealed record ScriptExportPublishedResult(ScriptExportRequest Request, ScriptExportOutcome Outcome,
    StagedStreamExportResult Publication)
{
    /// <summary>Maps only an actual cancellation receipt to the exact captured request occurrence.</summary>
    /// <param name="cancellation">The original handler or runner cancellation, never a file-existence inference.</param>
    /// <param name="requests">The captured ordered plan, including independent occurrences with equal record values.</param>
    /// <returns>The confirmed current item, or null for missing, foreign or mismatched receipts.</returns>
    /// <remarks>Read after execution drains. This does not read Source, acquire ownership, invoke a callback or alter processed counts.</remarks>
    internal static SequentialOperationItemResult<ScriptExportRequest, ScriptExportOutcome>? TryGetConfirmedItem(
        OperationCanceledException cancellation, IReadOnlyList<ScriptExportRequest> requests)
    {
        ArgumentNullException.ThrowIfNull(cancellation);
        ArgumentNullException.ThrowIfNull(requests);
        if (cancellation.Data[SequentialOperation<ScriptExportRequest, ScriptExportOutcome>.ReturnedResultDataKey]
                is SequentialOperationItemResult<ScriptExportRequest, ScriptExportOutcome> returned &&
            returned.Index >= 0 && returned.Index < requests.Count && ReferenceEquals(requests[returned.Index], returned.Input))
        {
            return returned;
        }
        if (cancellation.Data[ScriptExportOperation.PublishedResultDataKey] is not ScriptExportPublishedResult published)
        {
            return null;
        }
        for (var index = 0; index < requests.Count; index++)
        {
            if (ReferenceEquals(requests[index], published.Request))
            {
                return new SequentialOperationItemResult<ScriptExportRequest, ScriptExportOutcome>(index,
                    published.Request, published.Outcome);
            }
        }
        return null;
    }
}
