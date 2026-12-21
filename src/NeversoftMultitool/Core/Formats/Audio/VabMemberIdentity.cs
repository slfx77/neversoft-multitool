// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>A raw VAB waveform or a resolved cue of one exact companion sheet.</summary>
internal readonly record struct VabMemberIdentity(int SampleIndex, string? CueSheetPath = null, int? CueIndex = null)
{
    internal bool IsRaw => CueSheetPath is null && CueIndex is null;
}
