// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Preserves one original private PES packet's timing and byte coordinates without assigning it to an audio access unit.</summary>
/// <param name="PrivateStreamId">The original private channel byte.</param>
/// <param name="SourcePesOffset">The original file offset of the packet's four-byte start code.</param>
/// <param name="ElementaryOffset">The channel's framed elementary byte offset before this payload.</param>
/// <param name="PayloadLength">The payload length after the original private header.</param>
/// <param name="PrivateHeader">The original three or four private bytes packed in big-endian order, excluding the channel.</param>
/// <param name="PrivateHeaderLength">The number of private bytes represented by <paramref name="PrivateHeader"/>.</param>
/// <param name="PtsDtsFlags">The original two-bit PES timestamp flags.</param>
/// <param name="PresentationTimestamp90Khz">The original unsigned 33-bit PTS when structurally valid, otherwise null.</param>
/// <param name="DecodeTimestamp90Khz">The original unsigned 33-bit DTS when structurally valid, otherwise null.</param>
/// <param name="HasMalformedTimestamp">Whether declared timestamp fields have invalid flags, extents, prefixes or marker bits.</param>
/// <remarks>Missing timestamps are distinct from malformed fields. These observations do not establish an AU clock or decoder priming.</remarks>
internal readonly record struct PsmfAudioPacketTiming(
    byte PrivateStreamId,
    long SourcePesOffset,
    long ElementaryOffset,
    int PayloadLength,
    uint PrivateHeader,
    int PrivateHeaderLength,
    byte PtsDtsFlags,
    long? PresentationTimestamp90Khz,
    long? DecodeTimestamp90Khz,
    bool HasMalformedTimestamp);
