using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.CLI;

/// <summary>The legacy in-progress catalog shape; completed-only fields must remain absent.</summary>
internal sealed record N64AudioPendingReport(
    int SchemaVersion,
    string CompletionState,
    string Scope,
    N64RomAudioIdentity Identity,
    bool HasPinnedCueMap,
    string? CueMapUnavailableReason,
    IReadOnlyList<N64RomAudioEntry> Entries,
    int UnavailableEntries);
