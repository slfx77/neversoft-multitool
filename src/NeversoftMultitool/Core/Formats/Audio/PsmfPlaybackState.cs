// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Distinguishes an original-layout playback candidate from unsupported inventory and malformed source data.</summary>
internal enum PsmfPlaybackState
{
    /// <summary>The source cannot establish the implemented unambiguous original-track inventory.</summary>
    Unsupported,

    /// <summary>The complete source establishes the implemented track layout; actual codec admission remains necessary.</summary>
    Eligible,

    /// <summary>The source contains structurally invalid container data or an invalid selected ATRAC frame stream.</summary>
    Malformed
}
