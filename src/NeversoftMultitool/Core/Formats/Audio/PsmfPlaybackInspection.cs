// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Publishes a completed original PSMF inventory without claiming installed codec support or an independently decoded clock.</summary>
/// <param name="State">Whether the original source is an eligible layout, unsupported, or malformed.</param>
/// <param name="Diagnostic">The source classification diagnostic, or null for an eligible candidate.</param>
/// <param name="VideoStreamId">The sole matching declared and observed E0–EF identity, only for an eligible candidate.</param>
/// <param name="PrivateStreamId">The sole matching declared and observed private channel, or null when audio is absent or the source is ineligible.</param>
/// <param name="Audio">The complete validated ATRAC metadata, or null when audio is absent or the source is ineligible.</param>
/// <remarks>Audio absence requires both the declared directory and complete packet walk to agree. Eligibility does not
/// assign packet timestamps to audio frames or qualify custom decoding, priming, seeking or synchronization.</remarks>
internal sealed record PsmfPlaybackInspection(
    PsmfPlaybackState State,
    string? Diagnostic,
    byte? VideoStreamId,
    byte? PrivateStreamId,
    PsmfAudioProbeResult? Audio);
