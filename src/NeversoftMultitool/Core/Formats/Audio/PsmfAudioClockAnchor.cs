// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Associates an original pointer-selected ATRAC access unit with its unwrapped source clock.</summary>
/// <param name="Frame">The complete per-channel PCM frame index, before any presentation policy.</param>
/// <param name="Timestamp90Khz">The original PTS unwrapped onto the forward 90 kHz source clock.</param>
internal readonly record struct PsmfAudioClockAnchor(long Frame, long Timestamp90Khz);
