using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.CLI;

/// <summary>The legacy completed catalog shape, including an empty failures array on success.</summary>
internal sealed record N64AudioCompletedReport(
    int SchemaVersion,
    string CompletionState,
    string Scope,
    N64RomAudioIdentity Identity,
    bool HasPinnedCueMap,
    string? CueMapUnavailableReason,
    IReadOnlyList<N64RomAudioEntry> Entries,
    int SamplesWritten,
    int UnavailableEntries,
    IReadOnlyList<N64AudioReportFailure> Failures);
