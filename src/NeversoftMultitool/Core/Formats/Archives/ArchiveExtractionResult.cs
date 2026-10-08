namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Preserves legacy extraction progress rather than claiming that every processed entry produced a file.</summary>
/// <param name="ProcessedEntryCount">The last progress count, or the original listing count for successful GBA extraction.</param>
internal sealed record ArchiveExtractionResult(int ProcessedEntryCount);
