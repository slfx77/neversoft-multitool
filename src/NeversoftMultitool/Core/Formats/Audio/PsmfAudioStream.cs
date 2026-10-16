// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Describes validated PSMF audio framing without retaining any encoded frame payload.</summary>
/// <param name="Metadata">The selected original channel and complete frame counts.</param>
/// <param name="CodecParameters">The unchanged OMA-compatible ATRAC3+ layout bits.</param>
internal sealed record PsmfAudioStream(PsmfAudioProbeResult Metadata, ushort CodecParameters)
{
    /// <summary>The established successful video-only result, without a fabricated audio occurrence.</summary>
    internal static PsmfAudioStream Empty { get; } = new(PsmfAudioProbeResult.Empty, 0);
}
