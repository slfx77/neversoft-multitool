// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Carries selected ADS support and conservative source-clock facts for native playback admission.</summary>
/// <remarks>Timestamp values use the original unsigned 33-bit, 90 kHz PES clock. They are not unwrapped,
/// normalized, or a claim that another decoder selected the same video stream or clock epoch. First-packet
/// facts do not establish that later PES timestamps describe one continuous decoded ADS timeline.</remarks>
internal sealed record PssPlaybackAudioInspection
{
    /// <summary>Gets the private-audio admission result after the complete bounded packet walk.</summary>
    internal required PssPlaybackAudioState State { get; init; }

    /// <summary>Gets validated selected ADS metadata, including unsupported codec identity when available.</summary>
    internal PssAudioExtractor.PssAudioProbeResult? Audio { get; init; }

    /// <summary>Gets the exact original ADS codec or revision when a valid selected ADS header was admitted.</summary>
    internal uint? OriginalAdsCodec { get; init; }

    /// <summary>Gets the ordinary format diagnostic, or null when the selected result needs no diagnostic.</summary>
    internal string? Diagnostic { get; init; }

    /// <summary>Gets the first selected A0–AF private identity, even when its ADS header is malformed.</summary>
    internal byte? SelectedPrivateStreamId { get; init; }

    /// <summary>Gets the first video packet's E0–EF stream identity, for comparison with the selected decoder track.</summary>
    internal byte? FirstVideoStreamId { get; init; }

    /// <summary>Gets whether MPEG audio, unrecognized private packets, or a program map require separate interpretation.</summary>
    internal bool HasOtherAudioLikePackets { get; init; }

    /// <summary>Gets whether packets identify at least one additional A0–AF private stream.</summary>
    internal bool HasAdditionalPrivateAudioStreams { get; init; }

    /// <summary>Gets whether another E0–EF video identity occurs alongside the first selected video stream.</summary>
    internal bool HasAdditionalVideoStreams { get; init; }

    /// <summary>Gets whether every selected packet has the engine's FF/native-ID/00/00 PES payload prefix and its first header starts immediately afterward.</summary>
    /// <remarks>This is a framing fact; the source-specific playback adapter must still declare and qualify its clock policy.</remarks>
    internal bool HasEnginePrivatePrefix { get; init; }

    /// <summary>Gets the first video packet's validated MPEG-2 PES PTS when that packet also contains payload bytes.</summary>
    internal long? FirstVideoPresentationTimestamp90Khz { get; init; }

    /// <summary>Gets a structurally admitted header-bearing ADS packet PTS when its header and initial channel data share that packet.</summary>
    /// <remarks>This candidate does not establish the packet timestamp's semantic mapping to the first decoded sample.</remarks>
    internal long? FirstAdsPresentationTimestamp90Khz { get; init; }
}
