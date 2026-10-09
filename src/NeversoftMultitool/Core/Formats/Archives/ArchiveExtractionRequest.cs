namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Captures one independently selected archive, destination and existing format interpretation.</summary>
/// <param name="InputPath">The original physical input, including the path used for companion discovery.</param>
/// <param name="OutputDirectory">The caller's destination; each extractor retains its existing subdirectory policy.</param>
/// <param name="Format">The admitted extraction route.</param>
/// <param name="ListedEntryCount">The caller's listing count, used by the legacy GBA route without progress callbacks.</param>
/// <param name="Progress">Receives the extractor's original processed-entry progress, including existing skipped entries.</param>
/// <param name="RetainedInput">Optional borrowed single-input job lease acquired before queueing; the caller releases it after callbacks stop.</param>
/// <remarks>
///     This is a captured request, not an immutable byte snapshot. Retained jobs use their original cursor.
///     Other requests retain existing path behavior: legacy extractors reopen the physical input and
///     companions, own their handles for the synchronous extraction, and preserve previously written outputs on failure.
/// </remarks>
internal sealed record ArchiveExtractionRequest(string InputPath, string OutputDirectory,
    ArchiveExtractionFormat Format, int ListedEntryCount, Action<int, int>? Progress = null,
    RetainedArchiveExtractionLease? RetainedInput = null);
