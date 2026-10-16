// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Identifies one complete validated ATRAC frame independently of the surrounding packets' timestamp fields.</summary>
/// <param name="PrivateStreamId">The original private channel byte.</param>
/// <param name="FrameOrdinal">The zero-based frame ordinal within that channel.</param>
/// <param name="ElementaryOffset">The original framed elementary byte offset of the eight-byte frame header's first byte.</param>
/// <param name="FrameSize">The complete frame extent, including its eight-byte original header.</param>
/// <remarks>The header may span packets. No packet timestamp or private-header interpretation is inferred.</remarks>
internal readonly record struct PsmfAudioAccessUnit(
    byte PrivateStreamId,
    int FrameOrdinal,
    long ElementaryOffset,
    int FrameSize);
